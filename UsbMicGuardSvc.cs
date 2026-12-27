// USB Mic Auto Guard - Portable Windows Service (C# 5 / .NET Framework 4.x)
// Dynamically binds to the current default USB microphone (no hardcoded VID/PID,
// endpoint GUID, hub or port) and power-cycles its hub port on silent USB drop.
// Compile: csc.exe /nologo /target:winexe /out:UsbMicGuardSvc.exe /reference:System.ServiceProcess.dll UsbMicGuardSvc.cs

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace UsbMicGuardSvc
{
    internal static class Native
    {
        public const uint DIGCF_PRESENT = 0x00000002;
        public const uint SPDRP_DEVICEDESC = 0x00000000;
        public const uint SPDRP_SERVICE = 0x00000004;
        public const uint SPDRP_FRIENDLYNAME = 0x0000000C;
        public const uint SPDRP_ADDRESS = 0x00000016;
        public const uint IOCTL_USB_HUB_CYCLE_PORT = 0x220044;
        public const uint GENERIC_WRITE = 0x40000000;
        public const uint FILE_SHARE_READ = 0x00000001;
        public const uint FILE_SHARE_WRITE = 0x00000002;
        public const uint OPEN_EXISTING = 3;
        public const uint CR_SUCCESS = 0;

        public static readonly Guid GuidDevClassMedia = new Guid("4D36E96C-E325-11CE-BFC1-08002BE10318");
        public static readonly Guid GuidDevClassUsb = new Guid("88BAE032-5A81-49f0-BC3D-A4FF138216D6");

        [StructLayout(LayoutKind.Sequential)]
        public struct SP_DEVINFO_DATA
        {
            public uint cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct USB_CYCLE_PORT_PARAMS
        {
            public uint ConnectionIndex;
            public uint StatusReturned;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string enumerator, IntPtr hwndParent, uint flags);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetupDiEnumDeviceInfo(IntPtr deviceInfoSet, uint memberIndex, ref SP_DEVINFO_DATA deviceInfoData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetupDiGetDeviceInstanceIdW(IntPtr deviceInfoSet, ref SP_DEVINFO_DATA deviceInfoData, StringBuilder buffer, uint bufferSize, out uint requiredSize);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr deviceInfoSet, ref SP_DEVINFO_DATA deviceInfoData,
            uint property, out uint propertyRegDataType, byte[] propertyBuffer, uint propertyBufferSize, out uint requiredSize);

        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

        [DllImport("cfgmgr32.dll", ExactSpelling = true)]
        public static extern uint CM_Get_Parent(out uint pdnParent, uint dnDevInst, uint ulFlags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        public static extern uint CM_Get_Device_IDW(uint dnDevInst, StringBuilder buffer, uint bufferLen, uint ulFlags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        public static extern uint CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr CreateFileW(string fileName, uint desiredAccess, uint shareMode,
            IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(IntPtr hDevice, uint ioControlCode,
            ref USB_CYCLE_PORT_PARAMS inBuffer, uint inBufferSize, IntPtr outBuffer, uint outBufferSize,
            out uint bytesReturned, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr hObject);

        [DllImport("ole32.dll")]
        public static extern void CoTaskMemFree(IntPtr pv);
    }

    // Core Audio API: get the current default capture endpoint (Windows Vista+)
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(uint dataFlow, uint dwStateMask, out IntPtr ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(uint dataFlow, uint role, out IMMDevice ppEndpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr pClient);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr pClient);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int GetId(out IntPtr ppstrId);
        [PreserveSig] int GetState(out uint pdwState);
        [PreserveSig] int OpenPropertyStore(uint stgmAccess, out IntPtr ppProperties);
        [PreserveSig] int GetService(ref Guid iid, out IntPtr ppInterface);
        [PreserveSig] int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, out IntPtr ppInterface);
    }

    internal class UsbAudioDevice
    {
        public string InstanceId;
        public string VidPid;
        public string FriendlyName;
        public string DeviceDesc;
        public string Hub;
        public uint Port;
        public uint DevInst;
        public uint Address;
    }

    internal class Binding
    {
        public string VidPid;
        public string EndpointGuid;
        public string Name;
        public string Hub;
        public uint Port;
    }

    internal class GuardEngine
    {
        private const string CaptureKeyRoot = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture";
        private const string HubInterfaceGuid = "{f18a0e88-c30c-11d0-8815-00a0c906bed8}";
        private const string FriendlyNamePid = "{a45c254e-df1c-4efd-8020-67d146a850e0},2";

        private readonly string _dir;
        private readonly string _logPath;
        private readonly string _cachePath;
        private readonly string _configPath;
        private readonly string _bindingPath;
        private readonly ManualResetEvent _stop;

        private bool _followDefault = true;
        private string _forcedVidPid = "";
        private int _intervalSec = 2;
        private int _waitRecoverSec = 20;

        private Binding _bind;
        private int _miss = 0;
        private int _cycleCount = 0;
        private DateTime _lastAction = DateTime.MinValue;
        private DateTime _lastHeartbeat = DateTime.MinValue;

        public GuardEngine(string dir, ManualResetEvent stop)
        {
            _dir = dir;
            _logPath = Path.Combine(dir, "usb-mic-guard.log");
            _cachePath = Path.Combine(dir, "usb-mic-guard.port");
            _configPath = Path.Combine(dir, "UsbMicGuard.config");
            _bindingPath = Path.Combine(dir, "UsbMicGuard.binding");
            _stop = stop;
            LoadConfig();
            LoadCachedBinding();
        }

        private void LoadConfig()
        {
            try
            {
                if (!File.Exists(_configPath))
                {
                    File.WriteAllText(_configPath,
                        "# USB Mic Auto Guard configuration" + Environment.NewLine +
                        "# FollowDefault=1 binds to the Windows default input device automatically." + Environment.NewLine +
                        "# Set VidPid=USB\\VID_xxxx&PID_xxxx to pin a specific USB microphone." + Environment.NewLine +
                        "FollowDefault=1" + Environment.NewLine +
                        "VidPid=" + Environment.NewLine +
                        "IntervalSec=2" + Environment.NewLine +
                        "WaitRecoverSec=20" + Environment.NewLine, Encoding.ASCII);
                }
                foreach (string raw in File.ReadAllLines(_configPath))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq < 1) continue;
                    string k = line.Substring(0, eq).Trim();
                    string v = line.Substring(eq + 1).Trim();
                    if (k.Equals("FollowDefault", StringComparison.OrdinalIgnoreCase))
                        _followDefault = (v != "0" && !v.Equals("false", StringComparison.OrdinalIgnoreCase));
                    else if (k.Equals("VidPid", StringComparison.OrdinalIgnoreCase))
                        _forcedVidPid = v;
                    else if (k.Equals("IntervalSec", StringComparison.OrdinalIgnoreCase))
                    { int n; if (int.TryParse(v, out n) && n >= 1 && n <= 60) _intervalSec = n; }
                    else if (k.Equals("WaitRecoverSec", StringComparison.OrdinalIgnoreCase))
                    { int n; if (int.TryParse(v, out n) && n >= 5 && n <= 120) _waitRecoverSec = n; }
                }
            }
            catch { }
        }

        public void Log(string msg)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [SVC] " + msg;
            try { File.AppendAllText(_logPath, line + Environment.NewLine, Encoding.ASCII); }
            catch { }
            try
            {
                if (!EventLog.SourceExists("UsbMicGuard")) EventLog.CreateEventSource("UsbMicGuard", "Application");
                EventLog.WriteEntry("UsbMicGuard", msg, EventLogEntryType.Information);
            }
            catch { }
        }

        private void SaveBinding()
        {
            try
            {
                if (_bind == null) return;
                string text = "VidPid=" + _bind.VidPid + Environment.NewLine +
                              "EndpointGuid=" + _bind.EndpointGuid + Environment.NewLine +
                              "Name=" + _bind.Name + Environment.NewLine +
                              "Hub=" + _bind.Hub + Environment.NewLine +
                              "Port=" + _bind.Port + Environment.NewLine;
                File.WriteAllText(_bindingPath, text, Encoding.ASCII);
                File.WriteAllText(_cachePath, _bind.Hub + "|" + _bind.Port, Encoding.ASCII);
            }
            catch { }
        }

        private void LoadCachedBinding()
        {
            try
            {
                if (!File.Exists(_bindingPath)) return;
                Binding b = new Binding();
                foreach (string raw in File.ReadAllLines(_bindingPath))
                {
                    int eq = raw.IndexOf('=');
                    if (eq < 1) continue;
                    string k = raw.Substring(0, eq).Trim();
                    string v = raw.Substring(eq + 1).Trim();
                    if (k == "VidPid") b.VidPid = v;
                    else if (k == "EndpointGuid") b.EndpointGuid = v;
                    else if (k == "Name") b.Name = v;
                    else if (k == "Hub") b.Hub = v;
                    else if (k == "Port") { uint p; if (uint.TryParse(v, out p)) b.Port = p; }
                }
                if (!string.IsNullOrEmpty(b.VidPid) && !string.IsNullOrEmpty(b.Hub) && b.Port > 0)
                    _bind = b;
            }
            catch { }
        }

        // ---- Windows Core Audio: default capture endpoint GUID ----
        private bool _coreAudioLogged = false;

        private string GetDefaultCaptureEndpointGuid()
        {
            try
            {
                IMMDeviceEnumerator en = (IMMDeviceEnumerator)(new MMDeviceEnumeratorCom());
                IMMDevice dev = null;
                int hr = en.GetDefaultAudioEndpoint(1, 2, out dev); // eCapture, eCommunications
                if (hr < 0) hr = en.GetDefaultAudioEndpoint(1, 1, out dev); // eMultimedia
                if (hr < 0) hr = en.GetDefaultAudioEndpoint(1, 0, out dev); // eConsole
                if (hr < 0 || dev == null)
                {
                    if (!_coreAudioLogged)
                    {
                        _coreAudioLogged = true;
                        Log("CORE_AUDIO_UNAVAILABLE hr=0x" + hr.ToString("X8") + "; using USB audio device name matching");
                    }
                    return null;
                }
                IntPtr ptr = IntPtr.Zero;
                hr = dev.GetId(out ptr);
                if (hr < 0 || ptr == IntPtr.Zero) return null;
                string id = Marshal.PtrToStringUni(ptr);
                Native.CoTaskMemFree(ptr);
                if (string.IsNullOrEmpty(id)) return null;
                int dot = id.LastIndexOf('.');
                if (dot < 0 || dot + 1 >= id.Length) return null;
                return id.Substring(dot + 1).Trim('{', '}');
            }
            catch { return null; }
        }

        private static string ReadRegistryString(string keyPath, string valueName)
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(keyPath))
                {
                    if (k == null) return null;
                    object v = k.GetValue(valueName);
                    return (v == null) ? null : Convert.ToString(v);
                }
            }
            catch { return null; }
        }

        private static int ReadEndpointState(string endpointGuid)
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(CaptureKeyRoot + "\\{" + endpointGuid + "}"))
                {
                    if (k == null) return -1;
                    object v = k.GetValue("DeviceState");
                    return (v == null) ? -1 : Convert.ToInt32(v);
                }
            }
            catch { return -1; }
        }

        // Active capture endpoints: endpointGuid -> friendly name
        private static Dictionary<string, string> GetActiveCaptureNames()
        {
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (RegistryKey root = Registry.LocalMachine.OpenSubKey(CaptureKeyRoot))
                {
                    if (root == null) return result;
                    foreach (string sub in root.GetSubKeyNames())
                    {
                        try
                        {
                            using (RegistryKey dev = root.OpenSubKey(sub))
                            {
                                if (dev == null) continue;
                                object st = dev.GetValue("DeviceState");
                                if (st == null || Convert.ToInt32(st) != 1) continue;
                                using (RegistryKey prop = dev.OpenSubKey("Properties"))
                                {
                                    string name = (prop == null) ? null : Convert.ToString(prop.GetValue(FriendlyNamePid));
                                    result[sub.Trim('{', '}')] = name ?? "";
                                }
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return result;
        }

        // ---- SetupAPI: enumerate present USB audio devices + address map ----
        private static string ReadStringProp(IntPtr set, ref Native.SP_DEVINFO_DATA data, uint propId)
        {
            uint regType = 0, req = 0;
            if (!Native.SetupDiGetDeviceRegistryPropertyW(set, ref data, propId, out regType, null, 0, out req) && req == 0)
                return null;
            if (req == 0 || req > 4096) return null;
            byte[] buf = new byte[req];
            if (!Native.SetupDiGetDeviceRegistryPropertyW(set, ref data, propId, out regType, buf, req, out req))
                return null;
            return Encoding.Unicode.GetString(buf, 0, (int)req).TrimEnd('\0');
        }

        private static uint ReadAddressProp(IntPtr set, ref Native.SP_DEVINFO_DATA data)
        {
            uint regType = 0, req = 0;
            byte[] buf = new byte[16];
            if (Native.SetupDiGetDeviceRegistryPropertyW(set, ref data, Native.SPDRP_ADDRESS, out regType, buf, (uint)buf.Length, out req) && req >= 4)
                return (uint)BitConverter.ToInt32(buf, 0);
            return 0;
        }

        private static string GetInstanceId(IntPtr set, ref Native.SP_DEVINFO_DATA data)
        {
            StringBuilder sb = new StringBuilder(512);
            uint req = 0;
            if (!Native.SetupDiGetDeviceInstanceIdW(set, ref data, sb, (uint)sb.Capacity, out req)) return null;
            return sb.ToString();
        }

        private static string ExtractVidPid(string instanceId)
        {
            if (string.IsNullOrEmpty(instanceId)) return null;
            int a = instanceId.IndexOf("VID_", StringComparison.OrdinalIgnoreCase);
            int b = instanceId.IndexOf("PID_", StringComparison.OrdinalIgnoreCase);
            if (a < 0 || b < 0 || b < a) return null;
            int end = b + 4;
            while (end < instanceId.Length && char.IsLetterOrDigit(instanceId[end])) end++;
            return instanceId.Substring(a, end - a).ToUpperInvariant();
        }

        // Walks up CM_Get_Parent until a hub is found; port = SPDRP_ADDRESS of the hub's direct child.
        private static void ResolveHubAndPort(uint devInst, Dictionary<uint, uint> addressMap, out string hub, out uint port)
        {
            hub = null;
            port = 0;
            uint cur = devInst;
            for (int level = 0; level < 6; level++)
            {
                uint parent;
                if (Native.CM_Get_Parent(out parent, cur, 0) != Native.CR_SUCCESS) break;
                StringBuilder sb = new StringBuilder(512);
                if (Native.CM_Get_Device_IDW(parent, sb, (uint)sb.Capacity, 0) != Native.CR_SUCCESS) break;
                string parentId = sb.ToString();
                if (parentId.IndexOf("HUB", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    hub = parentId;
                    StringBuilder curId = new StringBuilder(512);
                    if (Native.CM_Get_Device_IDW(cur, curId, (uint)curId.Capacity, 0) == Native.CR_SUCCESS)
                    {
                        string enumPath = @"SYSTEM\CurrentControlSet\Enum\" + curId.ToString();
                        try
                        {
                            using (RegistryKey rk = Registry.LocalMachine.OpenSubKey(enumPath))
                            {
                                if (rk != null)
                                {
                                    object av = rk.GetValue("Address");
                                    if (av != null) port = Convert.ToUInt32(av);
                                    else
                                    {
                                        object lv = rk.GetValue("LocationInformation");
                                        string loc = (lv == null) ? "" : Convert.ToString(lv);
                                        int p = loc.IndexOf("Port_#", StringComparison.OrdinalIgnoreCase);
                                        if (p >= 0)
                                        {
                                            int q = p + 6;
                                            string digits = "";
                                            while (q < loc.Length && char.IsDigit(loc[q])) { digits += loc[q]; q++; }
                                            if (digits.Length > 0) port = uint.Parse(digits);
                                        }
                                    }
                                }
                            }
                        }
                        catch { }
                    }
                    if (port == 0)
                    {
                        uint addr;
                        if (!addressMap.TryGetValue(cur, out addr)) addr = 0;
                        port = addr;
                    }
                    return;
                }
                cur = parent;
            }
        }

        private static List<UsbAudioDevice> ScanUsbAudioDevices()
        {
            List<UsbAudioDevice> list = new List<UsbAudioDevice>();
            Dictionary<uint, uint> addressMap = new Dictionary<uint, uint>();
            Guid cls = Native.GuidDevClassMedia;
            IntPtr set = Native.SetupDiGetClassDevsW(ref cls, null, IntPtr.Zero, Native.DIGCF_PRESENT);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return list;
            try
            {
                Native.SP_DEVINFO_DATA data = new Native.SP_DEVINFO_DATA();
                data.cbSize = (uint)Marshal.SizeOf(typeof(Native.SP_DEVINFO_DATA));
                uint idx = 0;
                while (Native.SetupDiEnumDeviceInfo(set, idx++, ref data))
                {
                    string id = GetInstanceId(set, ref data);
                    if (string.IsNullOrEmpty(id)) continue;
                    uint addr = ReadAddressProp(set, ref data);
                    addressMap[data.DevInst] = addr;
                    if (!id.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase)) continue;
                    string service = ReadStringProp(set, ref data, Native.SPDRP_SERVICE);
                    if (string.IsNullOrEmpty(service) || !service.Equals("usbaudio", StringComparison.OrdinalIgnoreCase)) continue;
                    UsbAudioDevice d = new UsbAudioDevice();
                    d.InstanceId = id;
                    d.DevInst = data.DevInst;
                    d.Address = addr;
                    d.VidPid = ExtractVidPid(id);
                    d.FriendlyName = ReadStringProp(set, ref data, Native.SPDRP_FRIENDLYNAME) ?? "";
                    d.DeviceDesc = ReadStringProp(set, ref data, Native.SPDRP_DEVICEDESC) ?? "";
                    if (string.IsNullOrEmpty(d.VidPid)) continue;
                    ResolveHubAndPort(d.DevInst, addressMap, out d.Hub, out d.Port);
                    list.Add(d);
                }
            }
            finally { Native.SetupDiDestroyDeviceInfoList(set); }
            return list;
        }

        // Also collect addresses for non-MEDIA USB devices (composite parents) so port lookup never misses.
        private static Dictionary<uint, uint> ScanAllUsbAddresses()
        {
            Dictionary<uint, uint> map = new Dictionary<uint, uint>();
            Guid cls = Native.GuidDevClassUsb;
            IntPtr set = Native.SetupDiGetClassDevsW(ref cls, null, IntPtr.Zero, Native.DIGCF_PRESENT);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return map;
            try
            {
                Native.SP_DEVINFO_DATA data = new Native.SP_DEVINFO_DATA();
                data.cbSize = (uint)Marshal.SizeOf(typeof(Native.SP_DEVINFO_DATA));
                uint idx = 0;
                while (Native.SetupDiEnumDeviceInfo(set, idx++, ref data))
                {
                    uint addr = ReadAddressProp(set, ref data);
                    if (addr > 0) map[data.DevInst] = addr;
                }
            }
            finally { Native.SetupDiDestroyDeviceInfoList(set); }
            return map;
        }

        private static bool ExistsPresentComposite(string vidPid, List<UsbAudioDevice> audioDevices)
        {
            foreach (UsbAudioDevice d in audioDevices)
                if (d.VidPid == vidPid) return true;
            return false;
        }

        private static bool NameMatches(string endpointName, UsbAudioDevice d)
        {
            if (string.IsNullOrEmpty(endpointName)) return false;
            string e = endpointName.ToLowerInvariant();
            string n = (d.FriendlyName ?? "").ToLowerInvariant();
            string desc = (d.DeviceDesc ?? "").ToLowerInvariant();
            if (n.Length > 2 && e.IndexOf(n) >= 0) return true;
            if (desc.Length > 2 && e.IndexOf(desc) >= 0) return true;
            // Strip generic words such as "microphone" / "麦克风" and compare the hardware name
            string stripped = e.Replace("麦克风", " ").Replace("microphone", " ").Replace("(", " ").Replace(")", " ").Trim();
            stripped = stripped.Replace("  ", " ").Trim();
            if (stripped.Length > 2 && (n.IndexOf(stripped) >= 0 || desc.IndexOf(stripped) >= 0)) return true;
            return false;
        }

        // Resolve current target dynamically from default input endpoint + present USB audio devices.
        private Binding ResolveBinding(out List<UsbAudioDevice> present)
        {
            present = ScanUsbAudioDevices();
            Dictionary<uint, uint> addr = ScanAllUsbAddresses();
            foreach (UsbAudioDevice d in present)
            {
                if (d.Port == 0)
                {
                    string h;
                    uint p;
                    ResolveHubAndPort(d.DevInst, addr, out h, out p);
                    if (!string.IsNullOrEmpty(h)) { d.Hub = h; d.Port = p; }
                }
            }

            string defaultGuid = _followDefault ? GetDefaultCaptureEndpointGuid() : null;
            Dictionary<string, string> active = GetActiveCaptureNames();
            string endpointName = "";
            if (!string.IsNullOrEmpty(defaultGuid))
            {
                string fn;
                if (active.TryGetValue(defaultGuid, out fn)) endpointName = fn ?? "";
                if (string.IsNullOrEmpty(endpointName)) endpointName = ReadRegistryString(CaptureKeyRoot + "\\{" + defaultGuid + "}\\Properties", FriendlyNamePid) ?? "";
            }

            Binding b = new Binding();
            b.EndpointGuid = defaultGuid ?? "";
            UsbAudioDevice chosen = null;

            if (!string.IsNullOrEmpty(_forcedVidPid))
            {
                foreach (UsbAudioDevice d in present)
                    if (d.VidPid == _forcedVidPid) { chosen = d; break; }
            }
            if (chosen == null)
            {
                List<string> names = new List<string>();
                if (!string.IsNullOrEmpty(endpointName)) names.Add(endpointName);
                else if (active.Count == 1) foreach (string n in active.Values) names.Add(n);
                foreach (string cn in names)
                {
                    foreach (UsbAudioDevice d in present)
                        if (NameMatches(cn, d)) { chosen = d; break; }
                    if (chosen != null) break;
                }
            }
            if (chosen == null && present.Count == 1) chosen = present[0];

            if (chosen != null)
            {
                b.VidPid = chosen.VidPid;
                b.Name = string.IsNullOrEmpty(endpointName) ? (chosen.FriendlyName + " / " + chosen.DeviceDesc).Trim() : endpointName;
                b.Hub = chosen.Hub;
                b.Port = chosen.Port;
                return b;
            }
            return null;
        }

        private string CyclePort(string hub, uint port, out uint usbdStatus, out int lastErr)
        {
            usbdStatus = 0;
            lastErr = 0;
            string path = @"\\.\" + hub.Replace('\\', '#') + "#" + HubInterfaceGuid;
            IntPtr h = Native.CreateFileW(path, Native.GENERIC_WRITE,
                Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE,
                IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
            if (h == IntPtr.Zero || h == new IntPtr(-1))
            {
                lastErr = Marshal.GetLastWin32Error();
                return "CreateFile failed err=" + lastErr;
            }
            try
            {
                Native.USB_CYCLE_PORT_PARAMS p = new Native.USB_CYCLE_PORT_PARAMS();
                p.ConnectionIndex = port;
                uint bytes = 0;
                bool ok = Native.DeviceIoControl(h, Native.IOCTL_USB_HUB_CYCLE_PORT,
                    ref p, (uint)Marshal.SizeOf(typeof(Native.USB_CYCLE_PORT_PARAMS)),
                    IntPtr.Zero, 0, out bytes, IntPtr.Zero);
                usbdStatus = p.StatusReturned;
                if (!ok)
                {
                    lastErr = Marshal.GetLastWin32Error();
                    return "DeviceIoControl failed err=" + lastErr + " usbdStatus=" + usbdStatus;
                }
                return "OK usbdStatus=" + usbdStatus;
            }
            finally { Native.CloseHandle(h); }
        }

        // Escalation 1/2: use the built-in pnputil /restart-device (disable + enable by
        // instance ID). Works on an empty port / dropped device, no OS reboot required.
        // Devices sharing the hub briefly reconnect (2-5s).
        private string RestartNode(string instanceId)
        {
            try
            {
                string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "pnputil.exe");
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = exe;
                psi.Arguments = "/restart-device \"" + instanceId + "\"";
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    string o = p.StandardOutput.ReadToEnd();
                    string e = p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(30000))
                    {
                        try { p.Kill(); } catch { }
                        return "pnputil timeout";
                    }
                    string all = (o + " " + e).Replace("\r", " ").Replace("\n", " ").Trim();
                    if (all.Length > 220) all = all.Substring(0, 220);
                    return "pnputil exit=" + p.ExitCode + (all.Length > 0 ? " " + all : "");
                }
            }
            catch (Exception ex) { return "pnputil error " + ex.Message; }
        }

        // Walk up from the USB hub to its PCI host controller (dynamic, no hardcoding).
        private string FindParentController(string hubInstanceId)
        {
            uint cur;
            if (Native.CM_Locate_DevNodeW(out cur, hubInstanceId, 0) != Native.CR_SUCCESS) return "";
            for (int i = 0; i < 8; i++)
            {
                uint parent;
                if (Native.CM_Get_Parent(out parent, cur, 0) != Native.CR_SUCCESS) break;
                StringBuilder sb = new StringBuilder(512);
                if (Native.CM_Get_Device_IDW(parent, sb, (uint)sb.Capacity, 0) != Native.CR_SUCCESS) break;
                string id = sb.ToString();
                if (id.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase)) return id;
                cur = parent;
            }
            return "";
        }

        // Read-only diagnostic for -diag mode (no admin rights needed).
        public string Diag()
        {
            StringBuilder sb = new StringBuilder();
            Binding b = _bind;
            if (b == null)
            {
                List<UsbAudioDevice> ds;
                b = ResolveBinding(out ds);
            }
            sb.AppendLine("BIND " + (b == null ? "(none)" : b.VidPid + " hub=" + b.Hub + " port=" + b.Port));
            if (b == null || string.IsNullOrEmpty(b.Hub)) return sb.ToString();
            uint inst;
            uint cr = Native.CM_Locate_DevNodeW(out inst, b.Hub, 0);
            sb.AppendLine("HUB locate cr=" + cr + " devInst=" + inst);
            uint cur = inst;
            for (int i = 0; i < 8; i++)
            {
                uint parent;
                if (Native.CM_Get_Parent(out parent, cur, 0) != Native.CR_SUCCESS) break;
                StringBuilder id = new StringBuilder(512);
                if (Native.CM_Get_Device_IDW(parent, id, (uint)id.Capacity, 0) != Native.CR_SUCCESS) break;
                sb.AppendLine("  ANCESTOR[" + i + "] " + id.ToString());
                cur = parent;
            }
            sb.AppendLine("SCAN audio devices=" + ScanUsbAudioDevices().Count);
            sb.AppendLine("CONTROLLER " + (string.IsNullOrEmpty(FindParentController(b.Hub)) ? "(none)" : FindParentController(b.Hub)));
            return sb.ToString();
        }

        private bool WaitForRecovery(uint status, string stage)
        {
            DateTime deadline = DateTime.Now.AddSeconds(_waitRecoverSec);
            while (DateTime.Now < deadline && !_stop.WaitOne(1000))
            {
                List<UsbAudioDevice> d2;
                Binding re = ResolveBinding(out d2);
                if (re != null && re.VidPid == _bind.VidPid)
                {
                    _bind = re;
                    SaveBinding();
                    Log("AUTO_RECOVERED stage=" + stage + " usbdStatus=" + status);
                    return true;
                }
                if (ExistsPresentComposite(_bind.VidPid, d2) &&
                    (string.IsNullOrEmpty(_bind.EndpointGuid) || ReadEndpointState(_bind.EndpointGuid) == 1))
                {
                    Log("AUTO_RECOVERED stage=" + stage + " usbdStatus=" + status);
                    return true;
                }
            }
            return false;
        }

        private void WaitOrStop(int seconds)
        {
            for (int i = 0; i < seconds; i++)
                if (_stop.WaitOne(1000)) return;
        }

        public void Run()
        {
            Log("START mode=SERVICE followDefault=" + _followDefault + " forcedVidPid=" +
                (string.IsNullOrEmpty(_forcedVidPid) ? "(auto)" : _forcedVidPid) + " interval=" + _intervalSec + "s");

            List<UsbAudioDevice> present;
            Binding found = ResolveBinding(out present);
            if (found != null)
            {
                _bind = found;
                SaveBinding();
                Log("BOUND name=" + _bind.Name + " vidPid=" + _bind.VidPid +
                    " hub=" + _bind.Hub + " port=" + _bind.Port + " endpoint=" + _bind.EndpointGuid);
            }
            else
            {
                Log("BIND_PENDING no active USB microphone found; retrying every 10s");
            }
            _lastHeartbeat = DateTime.Now;

            while (!_stop.WaitOne(_intervalSec * 1000))
            {
                try
                {
                    List<UsbAudioDevice> devices;
                    Binding current = ResolveBinding(out devices);

                    // Dynamic re-bind: default input changed to another USB mic or device moved to another port
                    if (current != null && _bind != null &&
                        (current.VidPid != _bind.VidPid || current.Hub != _bind.Hub || current.Port != _bind.Port))
                    {
                        Log("TARGET_CHANGED from " + _bind.VidPid + "@" + _bind.Hub + ":" + _bind.Port +
                            " to " + current.VidPid + "@" + current.Hub + ":" + current.Port +
                            " name=" + current.Name);
                        _bind = current;
                        SaveBinding();
                        _miss = 0;
                        continue;
                    }
                    if (current != null && _bind == null)
                    {
                        _bind = current;
                        SaveBinding();
                        Log("BOUND name=" + _bind.Name + " vidPid=" + _bind.VidPid +
                            " hub=" + _bind.Hub + " port=" + _bind.Port + " endpoint=" + _bind.EndpointGuid);
                        _miss = 0;
                        continue;
                    }
                    if (current == null && _bind != null)
                    {
                        // No default USB mic, but our target may still be physically present
                        if (ExistsPresentComposite(_bind.VidPid, devices))
                        {
                            _miss = 0;
                            continue;
                        }
                    }

                    bool online = false;
                    if (_bind != null)
                    {
                        bool pnp = ExistsPresentComposite(_bind.VidPid, devices);
                        int epState = string.IsNullOrEmpty(_bind.EndpointGuid) ? 1 : ReadEndpointState(_bind.EndpointGuid);
                        online = pnp && epState == 1;
                        if (pnp && epState != 1 && epState >= 0)
                        {
                            // Endpoint exists but disabled; cycling the port would not help
                            if ((DateTime.Now - _lastHeartbeat).TotalMinutes >= 1)
                            {
                                _lastHeartbeat = DateTime.Now;
                                Log("ENDPOINT_DISABLED vidPid=" + _bind.VidPid + " state=" + epState);
                            }
                            _miss = 0;
                            continue;
                        }
                    }

                    if (online)
                    {
                        if (_miss >= 2) Log("RECOVERED externally after " + _miss + " checks");
                        _miss = 0;
                        if ((DateTime.Now - _lastHeartbeat).TotalMinutes >= 30)
                        {
                            _lastHeartbeat = DateTime.Now;
                            Log("HEARTBEAT online " + _bind.VidPid + " " + _bind.Name +
                                " hub=" + _bind.Hub + " port=" + _bind.Port);
                        }
                        continue;
                    }

                    _miss++;
                    if (_miss < 2) continue;
                    if (_bind == null || string.IsNullOrEmpty(_bind.Hub) || _bind.Port == 0)
                    {
                        Log("BIND_PENDING drop detected but no known hub/port; waiting for USB microphone");
                        _miss = 0;
                        WaitOrStop(10);
                        continue;
                    }

                    Log("DROP detected name=" + _bind.Name + " vidPid=" + _bind.VidPid +
                        " hub=" + _bind.Hub + " port=" + _bind.Port);
                    bool recovered = false;
                    bool cooled = false;

                    if ((DateTime.Now - _lastAction).TotalSeconds > 30)
                    {
                        _lastAction = DateTime.Now;
                        uint status;
                        int err;
                        string res = CyclePort(_bind.Hub, _bind.Port, out status, out err);
                        _cycleCount++;
                        Log("CYCLE #" + _cycleCount + " result=" + res);

                        // err=50/433/1167 means the device already dropped off the USB bus;
                        // cycling an empty port cannot work, so escalate immediately.
                        bool devGone = (err == 50 || err == 433 || err == 1167);
                        if (!devGone)
                            recovered = WaitForRecovery(status, "port-cycle");

                        if (!recovered)
                        {
                            Log("ESCALATE1 " + RestartNode(_bind.Hub));
                            recovered = WaitForRecovery(0, "hub-restart");
                        }
                        if (!recovered)
                        {
                            string ctrl = FindParentController(_bind.Hub);
                            if (string.IsNullOrEmpty(ctrl))
                                Log("ESCALATE2 no parent PCI host controller found for " + _bind.Hub);
                            else
                            {
                                Log("ESCALATE2 controller=" + ctrl + " " + RestartNode(ctrl));
                                recovered = WaitForRecovery(0, "xhci-controller-restart");
                            }
                        }
                        cooled = true;
                    }

                    if (!recovered)
                        Log("NEED_UNPLUG all automatic recovery stages failed; unplug/replug once (no reboot needed)");
                    _miss = 0;
                    _lastHeartbeat = DateTime.Now;
                    WaitOrStop(cooled ? 5 : 2);
                }
                catch (Exception ex)
                {
                    Log("ERROR " + ex.Message);
                    WaitOrStop(5);
                }
            }
            Log("STOP");
        }
    }

    public class UsbMicGuardService : ServiceBase
    {
        private GuardEngine _engine;
        private ManualResetEvent _stop;
        private Thread _worker;

        public UsbMicGuardService()
        {
            ServiceName = "UsbMicGuard";
            CanStop = true;
            CanShutdown = true;
            CanHandlePowerEvent = true;
        }

        protected override void OnStart(string[] args)
        {
            _stop = new ManualResetEvent(false);
            _engine = new GuardEngine(AppDomain.CurrentDomain.BaseDirectory, _stop);
            _worker = new Thread(new ThreadStart(_engine.Run));
            _worker.IsBackground = true;
            _worker.Start();
        }

        protected override void OnStop()
        {
            if (_stop != null) _stop.Set();
            if (_worker != null) _worker.Join(5000);
        }

        protected override void OnShutdown() { OnStop(); }

        protected override bool OnPowerEvent(PowerBroadcastStatus powerStatus) { return true; }

        public static int Main(string[] args)
        {
            if (args != null && args.Length > 0 && args[0].Equals("-diag", StringComparison.OrdinalIgnoreCase))
            {
                using (ManualResetEvent stop = new ManualResetEvent(true))
                {
                    GuardEngine eng = new GuardEngine(AppDomain.CurrentDomain.BaseDirectory, stop);
                    string report = eng.Diag();
                    try
                    {
                        File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "diag.txt"),
                            report, Encoding.UTF8);
                    }
                    catch { }
                    Console.WriteLine(report);
                }
                return 0;
            }
            if (args != null && args.Length > 0 && args[0].Equals("-notice", StringComparison.OrdinalIgnoreCase))
            {
                string bound = "";
                try
                {
                    string bf = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "UsbMicGuard.binding");
                    if (File.Exists(bf))
                    {
                        foreach (string line in File.ReadAllLines(bf))
                        {
                            if (line.StartsWith("Name=", StringComparison.OrdinalIgnoreCase))
                            {
                                bound = line.Substring(5).Trim();
                                break;
                            }
                        }
                    }
                }
                catch { }
                string msg = "USB Mic Auto Guard \u5b89\u88c5\u6210\u529f\uff01\r\n\r\n"
                    + "\u540e\u53f0\u670d\u52a1\u5df2\u542f\u52a8\u5e76\u8bbe\u4e3a\u5f00\u673a\u81ea\u52a8\u8fd0\u884c\u3002\r\n"
                    + "\u5df2\u81ea\u52a8\u7ed1\u5b9a\u5f53\u524d\u9ed8\u8ba4 USB \u9ea6\u514b\u98ce\uff0c\u6389\u7ebf\u4f1a\u81ea\u52a8\u6062\u590d\u3002";
                if (!string.IsNullOrEmpty(bound))
                    msg += "\r\n\r\n\u5f53\u524d\u7ed1\u5b9a\uff1a" + bound;
                System.Windows.Forms.MessageBox.Show(msg,
                    "USB Mic Auto Guard - \u5b89\u88c5\u6210\u529f",
                    System.Windows.Forms.MessageBoxButtons.OK,
                    System.Windows.Forms.MessageBoxIcon.Information);
                return 0;
            }
            if (args != null && args.Length > 0 && args[0].Equals("-console", StringComparison.OrdinalIgnoreCase))
            {
                using (ManualResetEvent stop = new ManualResetEvent(false))
                {
                    GuardEngine eng = new GuardEngine(AppDomain.CurrentDomain.BaseDirectory, stop);
                    eng.Run();
                }
                return 0;
            }
            ServiceBase.Run(new UsbMicGuardService());
            return 0;
        }
    }
}
