using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace UsbGuard
{
    /// <summary>Простой потокобезопасный лог в %ProgramData%\UsbGuard\usbguard.log</summary>
    internal static class Logger
    {
        private static readonly object Sync = new object();
        private static string _file;
        private static bool _folderHardened;

        public static string LogDirectory
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "UsbGuard");
            }
        }

        private static string FilePath
        {
            get
            {
                if (_file == null) _file = Path.Combine(LogDirectory, "usbguard.log");
                return _file;
            }
        }

        public static void Info(string message)
        {
            Write("INFO ", message);
        }

        public static void Warn(string message)
        {
            Write("WARN ", message);
        }

        public static void Error(string message)
        {
            Write("ERROR", message);
        }

        public static void Error(Exception ex)
        {
            if (ex == null) return;
            Write("ERROR", ex.GetType().Name + ": " + ex.Message);
        }

        private static void Write(string level, string message)
        {
            lock (Sync)
            {
                try
                {
                    Directory.CreateDirectory(LogDirectory);
                    if (!_folderHardened)
                    {
                        SecurityHelper.HardenDataFolder(LogDirectory);
                        _folderHardened = true;
                    }

                    FileInfo fi = new FileInfo(FilePath);
                    if (fi.Exists && fi.Length > 1024 * 1024)
                    {
                        try { fi.Delete(); } catch { }
                    }

                    string line = string.Format("{0:yyyy-MM-dd HH:mm:ss} [{1}] {2}\r\n",
                        DateTime.Now, level, message);
                    File.AppendAllText(FilePath, line, System.Text.Encoding.UTF8);
                }
                catch
                {
                    // Логирование не должно ронять приложение.
                }
            }
        }
    }

    internal static class SecurityHelper
    {
        public static bool IsAdministrator()
        {
            // Проверяем флаг повышения токена: быстро и без обращения к группам/SAM.
            IntPtr token;
            if (!Native.OpenProcessToken(Native.GetCurrentProcess(), Native.TOKEN_QUERY, out token))
                return false;

            try
            {
                int elevated;
                int size;
                if (!Native.GetTokenInformation(token, Native.TokenElevation, out elevated, sizeof(int), out size))
                    return false;
                return elevated != 0;
            }
            finally
            {
                Native.CloseHandle(token);
            }
        }

        public static void RelaunchElevated()
        {
            try
            {
                string exe = System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo();
                psi.FileName = exe;
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                System.Diagnostics.Process.Start(psi);
            }
            catch
            {
                // Пользователь отказался от UAC.
            }
        }

        /// <summary>Закрывает папку данных: SYSTEM и Администраторы - полный доступ, остальным - ничего.</summary>
        public static void HardenDataFolder(string directory)
        {
            try
            {
                DirectoryInfo di = new DirectoryInfo(directory);
                if (!di.Exists) return;

                DirectorySecurity sec = di.GetAccessControl();
                sec.SetAccessRuleProtection(true, false);

                foreach (FileSystemAccessRule rule in sec.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                {
                    try { sec.RemoveAccessRule(rule); } catch { }
                }

                SecurityIdentifier system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
                SecurityIdentifier admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);

                const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
                sec.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
                sec.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));

                di.SetAccessControl(sec);
            }
            catch
            {
            }
        }

        /// <summary>
        /// Защищает папку установки: SYSTEM и Администраторы - полный доступ, Пользователи - только чтение/запуск.
        /// Обычный пользователь не сможет подменить exe-файл службы.
        /// </summary>
        public static void HardenInstallFolder(string directory)
        {
            try
            {
                DirectoryInfo di = new DirectoryInfo(directory);
                if (!di.Exists) return;

                DirectorySecurity sec = di.GetAccessControl();
                sec.SetAccessRuleProtection(true, false);

                foreach (FileSystemAccessRule rule in sec.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                {
                    try { sec.RemoveAccessRule(rule); } catch { }
                }

                SecurityIdentifier system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
                SecurityIdentifier admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
                SecurityIdentifier users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);

                const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
                sec.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
                sec.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
                sec.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize, inherit, PropagationFlags.None, AccessControlType.Allow));

                di.SetAccessControl(sec);
            }
            catch
            {
            }
        }
    }

    internal static class ConsoleHelper
    {
        private static bool _tried;
        private static StreamWriter _out;

        /// <summary>Подключается к консоли родительского процесса (для режимов CLI).</summary>
        public static void Attach()
        {
            if (_tried) return;
            _tried = true;
            try
            {
                // Если stdout перенаправлен в файл/пайп — пишем туда, консоль не нужна.
                if (!Console.IsOutputRedirected)
                {
                    Native.AttachConsole(Native.ATTACH_PARENT_PROCESS);
                }
                _out = new StreamWriter(Console.OpenStandardOutput());
                _out.AutoFlush = true;
            }
            catch
            {
                _out = null;
            }
        }

        public static void Info(string message)
        {
            if (_out != null) { try { _out.WriteLine(message); } catch { } }
            Logger.Info(message);
        }

        public static void Error(string message)
        {
            if (_out != null) { try { _out.WriteLine("ОШИБКА: " + message); } catch { } }
            Logger.Error(message);
        }
    }
}
