using System;
using System.Runtime.InteropServices;

namespace UsbGuard
{
    /// <summary>Обёртки над Win32 API: диспетчер устройств (cfgmgr32) и SCM (advapi32).</summary>
    internal static class Native
    {
        // ---------------- cfgmgr32 ----------------
        public const int CR_SUCCESS = 0x00000000;
        public const int CR_BUFFER_SMALL = 0x0000001A;

        public const int CM_LOCATE_DEVNODE_NORMAL = 0x00000000;
        public const int CM_GETIDLIST_FILTER_ENUMERATOR = 0x00000001;
        public const int CM_GETIDLIST_FILTER_SERVICE = 0x00000002;
        public const int CM_GETIDLIST_FILTER_PRESENT = 0x00000100;

        public const int CM_DRP_DEVICEDESC = 0x00000000;
        public const int CM_DRP_SERVICE = 0x00000007;
        public const int CM_DRP_CLASS = 0x00000008;
        public const int CM_DRP_COMPATIBLEIDS = 0x0000000D;

        public const uint DN_HAS_PROBLEM = 0x00000400;
        public const int CM_PROB_DISABLED = 22;
        public const int CM_PROB_FAILED_START = 10;
        public const int CM_PROB_FAILED_INSTALL = 28;

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        public static extern int CM_Get_Device_ID_List_SizeW(out int pulLen, string pszFilter, int ulFlags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        public static extern int CM_Get_Device_ID_ListW(string pszFilter, [Out] char[] buffer, int bufferLen, int ulFlags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        public static extern int CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, int ulFlags);

        [DllImport("cfgmgr32.dll")]
        public static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint dnDevInst, int ulFlags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        public static extern int CM_Get_DevNode_Registry_PropertyW(uint dnDevInst, int ulProperty,
            out int pulRegDataType, [Out] char[] buffer, ref int pulLength, int ulFlags);

        [DllImport("cfgmgr32.dll")]
        public static extern int CM_Disable_DevNode(uint dnDevInst, int ulFlags);

        [DllImport("cfgmgr32.dll")]
        public static extern int CM_Enable_DevNode(uint dnDevInst, int ulFlags);

        [DllImport("cfgmgr32.dll")]
        public static extern int CM_Reenumerate_DevNode(uint dnDevInst, int ulFlags);

        // ---------------- kernel32 ----------------
        public const int ATTACH_PARENT_PROCESS = -1;

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool AttachConsole(int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool MoveFileExW(string existing, string newName, int flags);

        public const int MOVEFILE_DELAY_UNTIL_REBOOT = 0x00000004;

        [DllImport("kernel32.dll")]
        public static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr handle);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool GetTokenInformation(IntPtr tokenHandle, int tokenInformationClass,
            out int tokenInformation, int tokenInformationLength, out int returnLength);

        public const uint TOKEN_QUERY = 0x0008;
        public const int TokenElevation = 20;

        // ---------------- advapi32 / SCM ----------------
        public const uint SC_MANAGER_CONNECT = 0x0001;
        public const uint SC_MANAGER_CREATE_SERVICE = 0x0002;
        public const uint SC_MANAGER_ALL_ACCESS = 0xF003F;

        public const uint SERVICE_QUERY_CONFIG = 0x0001;
        public const uint SERVICE_CHANGE_CONFIG = 0x0002;
        public const uint SERVICE_QUERY_STATUS = 0x0004;
        public const uint SERVICE_START = 0x0010;
        public const uint SERVICE_STOP = 0x0020;
        public const uint SERVICE_ALL_ACCESS = 0xF01FF;

        public const uint SERVICE_WIN32_OWN_PROCESS = 0x00000010;
        public const uint SERVICE_AUTO_START = 0x00000002;
        public const uint SERVICE_ERROR_NORMAL = 0x00000001;

        public const uint SERVICE_CONFIG_DESCRIPTION = 1;
        public const uint SERVICE_CONFIG_FAILURE_ACTIONS = 2;
        public const uint SERVICE_CONFIG_FAILURE_ACTIONS_FLAG = 4;

        public const int SC_ACTION_RESTART = 1;
        public const int DACL_SECURITY_INFORMATION = 0x00000004;

        [StructLayout(LayoutKind.Sequential)]
        public struct SC_ACTION
        {
            public int Type;
            public int Delay;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SERVICE_FAILURE_ACTIONS
        {
            public int dwResetPeriod;
            public IntPtr lpRebootMsg;
            public IntPtr lpCommand;
            public int cActions;
            public IntPtr lpsaActions;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SERVICE_DESCRIPTION
        {
            public IntPtr lpDescription;
        }

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr OpenSCManagerW(string machineName, string databaseName, uint access);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr OpenServiceW(IntPtr scManager, string serviceName, uint access);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr CreateServiceW(IntPtr scManager, string serviceName, string displayName,
            uint desiredAccess, uint serviceType, uint startType, uint errorControl,
            string binaryPathName, string loadOrderGroup, IntPtr tagId,
            string dependencies, string accountName, string password);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool ChangeServiceConfigW(IntPtr service, uint serviceType, uint startType,
            uint errorControl, string binaryPathName, string loadOrderGroup, IntPtr tagId,
            string dependencies, string accountName, string password, string displayName);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool ChangeServiceConfig2W(IntPtr service, uint infoLevel, IntPtr info);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool DeleteService(IntPtr service);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool CloseServiceHandle(IntPtr handle);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool SetServiceObjectSecurity(IntPtr service, int securityInfo, byte[] descriptor);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl,
            uint revision, out IntPtr descriptor, out uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr LocalFree(IntPtr handle);
    }
}
