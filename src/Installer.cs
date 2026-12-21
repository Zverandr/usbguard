using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using Microsoft.Win32;

namespace UsbGuard
{
    internal static class Installer
    {
        public const string ServiceName = "UsbGuard";
        public const string Brand = @"USBDRIVE (OFF\ON)";
        // Имя файла ярлыка: в путях Windows обратный слэш недопустим.
        public const string ShortcutName = "USBDRIVE (OFF-ON)";
        public const string DisplayName = Brand + " (защита от USB-накопителей)";
        public const string Description =
            "Блокирует USB-накопители (флешки, внешние диски), не затрагивая мыши, клавиатуры и веб-камеры. " +
            "Служба работает от имени SYSTEM и контролирует неизменность политики.";
        public const string WatchdogTask = "UsbGuardWatchdog";

        public const int StartAuto = 2;
        public const int StartManual = 3;
        public const int StartDisabled = 4;

        // Стандартный дескриптор службы: SYSTEM/Администраторы - полный доступ,
        // интерактивные пользователи - только чтение состояния (без остановки).
        private const string ServiceSddl =
            "D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)";

        public static string InstallDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "UsbGuard"); }
        }

        public static string InstalledExe
        {
            get { return Path.Combine(InstallDir, "UsbGuard.exe"); }
        }

        public static string CurrentExe
        {
            get { return Process.GetCurrentProcess().MainModule.FileName; }
        }

        // ------------------------------------------------------------------
        public static int Install()
        {
            ConsoleHelper.Attach();
            if (!SecurityHelper.IsAdministrator())
            {
                ConsoleHelper.Error("Установка требует прав администратора.");
                return 5;
            }

            try
            {
                string src = CurrentExe;
                bool alreadyInstalled = string.Equals(src, InstalledExe, StringComparison.OrdinalIgnoreCase);

                if (!alreadyInstalled)
                {
                    if (ServiceExists() && ServiceRunning()) StopService();
                    Directory.CreateDirectory(InstallDir);
                    File.Copy(src, InstalledExe, true);
                    ConsoleHelper.Info("Файл скопирован: " + InstalledExe);
                }

                CreateOrUpdateService();
                SecurityHelper.HardenInstallFolder(InstallDir);
                SecurityHelper.HardenDataFolder(Logger.LogDirectory);
                CreateShortcut();
                CreateWatchdogTask();
                StartService();

                ConsoleHelper.Info("Готово. Служба «" + ServiceName + "» установлена и запущена.");
                ConsoleHelper.Info("Ярлык «" + Brand + "» добавлен на рабочий стол.");
                return 0;
            }
            catch (Exception ex)
            {
                ConsoleHelper.Error(ex.Message);
                return 1;
            }
        }

        public static int Uninstall()
        {
            ConsoleHelper.Attach();
            if (!SecurityHelper.IsAdministrator())
            {
                ConsoleHelper.Error("Удаление требует прав администратора.");
                return 5;
            }

            try
            {
                if (ServiceExists())
                {
                    try { StopService(); } catch (Exception ex) { Logger.Error(ex); }
                    DeleteService();
                    ConsoleHelper.Info("Служба удалена.");
                }

                DeleteWatchdogTask();
                UsbPolicy.RestoreAll();
                StateStore.SetBlocked(false);
                ConsoleHelper.Info("Политика блокировки снята, накопители разблокированы.");

                try
                {
                    if (Directory.Exists(Logger.LogDirectory)) Directory.Delete(Logger.LogDirectory, true);
                }
                catch { }

                if (!string.Equals(CurrentExe, InstalledExe, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        if (File.Exists(InstalledExe))
                            Native.MoveFileExW(InstalledExe, null, Native.MOVEFILE_DELAY_UNTIL_REBOOT);
                        if (Directory.Exists(InstallDir)) Directory.Delete(InstallDir, true);
                    }
                    catch (Exception ex)
                    {
                        ConsoleHelper.Error("Не удалось удалить папку программы: " + ex.Message);
                    }
                }

                try
                {
                    string desktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
                    foreach (string name in new string[] { ShortcutName + ".lnk", "Зверев программист.lnk", "USB Guard.lnk" })
                    {
                        string shortcut = Path.Combine(desktop, name);
                        if (File.Exists(shortcut)) File.Delete(shortcut);
                    }
                }
                catch { }

                ConsoleHelper.Info("Удаление завершено.");
                return 0;
            }
            catch (Exception ex)
            {
                ConsoleHelper.Error(ex.Message);
                return 1;
            }
        }

        /// <summary>Вызывается сторожевым заданием: чинит службу и политику.</summary>
        public static int Repair()
        {
            try
            {
                if (!ServiceExists()) return 0;
                // Если службу намеренно отключили из интерфейса — не поднимаем её.
                if (GetServiceStartType() == StartDisabled) return 0;
                if (!ServiceRunning()) StartService();
                bool blocked = StateStore.IsBlocked();
                UsbPolicy.EnforceSafe(blocked, blocked);
                return 0;
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
                return 1;
            }
        }

        // ------------------------------------------------------------------ остановка / включение службы
        public static int GetServiceStartType()
        {
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + ServiceName))
                {
                    if (key == null) return 0;
                    object value = key.GetValue("Start");
                    return value is int ? (int)value : 0;
                }
            }
            catch
            {
                return 0;
            }
        }

        public static bool SetServiceStartType(int startType)
        {
            IntPtr scm = Native.OpenSCManagerW(null, null, Native.SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero) return false;
            IntPtr service = IntPtr.Zero;
            try
            {
                service = Native.OpenServiceW(scm, ServiceName, Native.SERVICE_CHANGE_CONFIG);
                if (service == IntPtr.Zero) return false;

                const uint noChange = 0xFFFFFFFF;
                bool ok = Native.ChangeServiceConfigW(service, noChange, (uint)startType, noChange,
                    null, null, IntPtr.Zero, null, null, null, null);
                if (ok) Logger.Info("Тип запуска службы изменён на " + startType);
                else Logger.Warn("Не удалось изменить тип запуска службы: " + Marshal.GetLastWin32Error());
                return ok;
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
                return false;
            }
            finally
            {
                if (service != IntPtr.Zero) Native.CloseServiceHandle(service);
                Native.CloseServiceHandle(scm);
            }
        }

        /// <summary>
        /// Полное отключение: снимает блокировку, останавливает службу и убирает её с автозапуска,
        /// а также выключает сторожевое задание, чтобы оно не подняло службу обратно.
        /// </summary>
        public static int DisableService()
        {
            ConsoleHelper.Attach();
            if (!SecurityHelper.IsAdministrator())
            {
                ConsoleHelper.Error("Требуются права администратора.");
                return 5;
            }

            try
            {
                if (!ServiceExists())
                {
                    ConsoleHelper.Error("Служба «" + Brand + "» не установлена.");
                    return 2;
                }

                DisableWatchdogTask();

                // Сначала снимаем блокировку, чтобы накопители остались рабочими.
                string reply = IpcClient.Send(IpcProtocol.Unblock, 20000);
                if (reply == null)
                {
                    StateStore.SetBlocked(false);
                    UsbPolicy.RestoreAll();
                }

                SetServiceStartType(StartDisabled);
                StopService();

                ConsoleHelper.Info("Служба остановлена и снята с автозапуска. USB-накопители разблокированы.");
                return 0;
            }
            catch (Exception ex)
            {
                ConsoleHelper.Error(ex.Message);
                return 1;
            }
        }

        /// <summary>Обратное включение: автозапуск, сторожевое задание и запуск службы.</summary>
        public static int EnableService()
        {
            ConsoleHelper.Attach();
            if (!SecurityHelper.IsAdministrator())
            {
                ConsoleHelper.Error("Требуются права администратора.");
                return 5;
            }

            try
            {
                if (!ServiceExists())
                {
                    ConsoleHelper.Error("Служба «" + Brand + "» не установлена. Запустите установку.");
                    return 2;
                }

                SetServiceStartType(StartAuto);
                CreateWatchdogTask();
                StartService();

                ConsoleHelper.Info("Служба включена и запущена.");
                return 0;
            }
            catch (Exception ex)
            {
                ConsoleHelper.Error(ex.Message);
                return 1;
            }
        }

        // ------------------------------------------------------------------ служба
        private static void CreateOrUpdateService()
        {
            IntPtr scm = Native.OpenSCManagerW(null, null, Native.SC_MANAGER_ALL_ACCESS);
            if (scm == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenSCManager");

            IntPtr service = IntPtr.Zero;
            try
            {
                string binPath = "\"" + InstalledExe + "\" --service";
                service = Native.OpenServiceW(scm, ServiceName, Native.SERVICE_ALL_ACCESS);

                if (service == IntPtr.Zero)
                {
                    service = Native.CreateServiceW(scm, ServiceName, DisplayName, Native.SERVICE_ALL_ACCESS,
                        Native.SERVICE_WIN32_OWN_PROCESS, Native.SERVICE_AUTO_START, Native.SERVICE_ERROR_NORMAL,
                        binPath, null, IntPtr.Zero, null, null, null);

                    if (service == IntPtr.Zero)
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateService");

                    ConsoleHelper.Info("Служба создана.");
                }
                else
                {
                    Native.ChangeServiceConfigW(service, Native.SERVICE_WIN32_OWN_PROCESS, Native.SERVICE_AUTO_START,
                        Native.SERVICE_ERROR_NORMAL, binPath, null, IntPtr.Zero, null, null, null, DisplayName);
                    ConsoleHelper.Info("Параметры службы обновлены.");
                }

                SetDescription(service);
                SetFailureActions(service);
                SetServiceSddl(service);
            }
            finally
            {
                if (service != IntPtr.Zero) Native.CloseServiceHandle(service);
                Native.CloseServiceHandle(scm);
            }
        }

        private static void SetDescription(IntPtr service)
        {
            IntPtr text = Marshal.StringToHGlobalUni(Description);
            IntPtr info = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Native.SERVICE_DESCRIPTION)));
            try
            {
                Native.SERVICE_DESCRIPTION sd = new Native.SERVICE_DESCRIPTION();
                sd.lpDescription = text;
                Marshal.StructureToPtr(sd, info, false);
                Native.ChangeServiceConfig2W(service, Native.SERVICE_CONFIG_DESCRIPTION, info);
            }
            finally
            {
                Marshal.FreeHGlobal(info);
                Marshal.FreeHGlobal(text);
            }
        }

        private static void SetFailureActions(IntPtr service)
        {
            int actionSize = Marshal.SizeOf(typeof(Native.SC_ACTION));
            Native.SC_ACTION[] actions = new Native.SC_ACTION[]
            {
                new Native.SC_ACTION(), new Native.SC_ACTION(), new Native.SC_ACTION()
            };
            for (int i = 0; i < actions.Length; i++)
            {
                actions[i].Type = Native.SC_ACTION_RESTART;
                actions[i].Delay = 5000;
            }

            IntPtr actionsPtr = Marshal.AllocHGlobal(actionSize * actions.Length);
            IntPtr infoPtr = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Native.SERVICE_FAILURE_ACTIONS)));
            IntPtr flagPtr = Marshal.AllocHGlobal(4);
            try
            {
                for (int i = 0; i < actions.Length; i++)
                    Marshal.StructureToPtr(actions[i], new IntPtr(actionsPtr.ToInt64() + i * actionSize), false);

                Native.SERVICE_FAILURE_ACTIONS sfa = new Native.SERVICE_FAILURE_ACTIONS();
                sfa.dwResetPeriod = 86400;
                sfa.cActions = actions.Length;
                sfa.lpsaActions = actionsPtr;
                Marshal.StructureToPtr(sfa, infoPtr, false);

                Native.ChangeServiceConfig2W(service, Native.SERVICE_CONFIG_FAILURE_ACTIONS, infoPtr);

                Marshal.WriteInt32(flagPtr, 1);
                Native.ChangeServiceConfig2W(service, Native.SERVICE_CONFIG_FAILURE_ACTIONS_FLAG, flagPtr);
            }
            finally
            {
                Marshal.FreeHGlobal(flagPtr);
                Marshal.FreeHGlobal(infoPtr);
                Marshal.FreeHGlobal(actionsPtr);
            }
        }

        private static void SetServiceSddl(IntPtr service)
        {
            IntPtr descriptor;
            uint size;
            if (!Native.ConvertStringSecurityDescriptorToSecurityDescriptorW(ServiceSddl, 1, out descriptor, out size))
                return;

            try
            {
                byte[] bytes = new byte[size];
                Marshal.Copy(descriptor, bytes, 0, (int)size);
                Native.SetServiceObjectSecurity(service, Native.DACL_SECURITY_INFORMATION, bytes);
            }
            finally
            {
                Native.LocalFree(descriptor);
            }
        }

        private static void DeleteService()
        {
            IntPtr scm = Native.OpenSCManagerW(null, null, Native.SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenSCManager");
            IntPtr service = Native.OpenServiceW(scm, ServiceName, Native.SERVICE_ALL_ACCESS);
            if (service != IntPtr.Zero)
            {
                if (!Native.DeleteService(service))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "DeleteService");
                Native.CloseServiceHandle(service);
            }
            Native.CloseServiceHandle(scm);
        }

        // ------------------------------------------------------------------ состояние службы
        public static bool ServiceExists()
        {
            try
            {
                using (ServiceController controller = new ServiceController(ServiceName))
                {
                    ServiceControllerStatus status = controller.Status;
                    return (int)status > 0; // обращение к Status бросает исключение, если службы нет
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool ServiceRunning()
        {
            try
            {
                using (ServiceController controller = new ServiceController(ServiceName))
                {
                    return controller.Status == ServiceControllerStatus.Running;
                }
            }
            catch
            {
                return false;
            }
        }

        public static string GetServiceStateText()
        {
            try
            {
                using (ServiceController controller = new ServiceController(ServiceName))
                {
                    if (controller.Status == ServiceControllerStatus.Running) return "работает";
                    if (GetServiceStartType() == StartDisabled) return "отключена";

                    switch (controller.Status)
                    {
                        case ServiceControllerStatus.Running: return "работает";
                        case ServiceControllerStatus.Stopped: return "остановлена";
                        case ServiceControllerStatus.StartPending: return "запускается";
                        case ServiceControllerStatus.StopPending: return "останавливается";
                        default: return controller.Status.ToString();
                    }
                }
            }
            catch
            {
                return "не установлена";
            }
        }

        public static void StartService()
        {
            using (ServiceController controller = new ServiceController(ServiceName))
            {
                if (controller.Status != ServiceControllerStatus.Running)
                {
                    controller.Start();
                    controller.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(20));
                }
            }
        }

        public static void StopService()
        {
            using (ServiceController controller = new ServiceController(ServiceName))
            {
                if (controller.Status != ServiceControllerStatus.Stopped)
                {
                    controller.Stop();
                    controller.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20));
                }
            }
        }

        // ------------------------------------------------------------------ ярлык и сторож
        private static void CreateShortcut()
        {
            try
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
                string link = Path.Combine(desktop, ShortcutName + ".lnk");

                foreach (string legacyName in new string[] { "Зверев программист.lnk", "USB Guard.lnk" })
                {
                    string legacy = Path.Combine(desktop, legacyName);
                    if (File.Exists(legacy)) File.Delete(legacy);
                }

                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return;
                object shell = Activator.CreateInstance(shellType);
                object shortcut = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { link });
                Type shortcutType = shortcut.GetType();
                shortcutType.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { InstalledExe });
                shortcutType.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { InstallDir });
                shortcutType.InvokeMember("Description", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { Brand + " - блокировка USB-накопителей" });
                shortcutType.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, shortcut, null);
                Marshal.ReleaseComObject(shortcut);
                Marshal.ReleaseComObject(shell);
            }
            catch (Exception ex)
            {
                Logger.Warn("Не удалось создать ярлык: " + ex.Message);
            }
        }

        private static void CreateWatchdogTask()
        {
            string xmlPath = Path.Combine(Path.GetTempPath(), "usbguard-task.xml");
            try
            {
                string xml = string.Format(
@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo>
    <Description>USBDRIVE (OFF\ON): контроль работы службы защиты</Description>
  </RegistrationInfo>
  <Triggers>
    <CalendarTrigger>
      <Repetition>
        <Interval>PT5M</Interval>
        <Duration>P1D</Duration>
        <StopAtDurationEnd>false</StopAtDurationEnd>
      </Repetition>
      <StartBoundary>2020-01-01T00:00:00</StartBoundary>
      <Enabled>true</Enabled>
      <ScheduleByDay>
        <DaysInterval>1</DaysInterval>
      </ScheduleByDay>
    </CalendarTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <UserId>S-1-5-18</UserId>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>true</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT10M</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>{0}</Command>
      <Arguments>--repair</Arguments>
    </Exec>
  </Actions>
</Task>", InstalledExe);

                File.WriteAllText(xmlPath, xml, new UnicodeEncoding(false, true));

                string output;
                int code = RunTool("schtasks.exe",
                    "/Create /TN \"" + WatchdogTask + "\" /XML \"" + xmlPath + "\" /F", out output);
                if (code == 0) Logger.Info("Сторожевое задание создано.");
                else Logger.Warn("schtasks вернул " + code + ": " + output);
            }
            catch (Exception ex)
            {
                Logger.Warn("Не удалось создать сторожевое задание: " + ex.Message);
            }
            finally
            {
                try { if (File.Exists(xmlPath)) File.Delete(xmlPath); } catch { }
            }
        }

        private static void DeleteWatchdogTask()
        {
            try
            {
                string output;
                RunTool("schtasks.exe", "/Delete /TN \"" + WatchdogTask + "\" /F", out output);
            }
            catch
            {
            }
        }

        /// <summary>Отключает сторожевое задание, чтобы оно не подняло службу обратно.</summary>
        private static void DisableWatchdogTask()
        {
            try
            {
                string output;
                int code = RunTool("schtasks.exe", "/Change /TN \"" + WatchdogTask + "\" /DISABLE", out output);
                if (code == 0) Logger.Info("Сторожевое задание отключено.");
                else Logger.Warn("Не удалось отключить сторожевое задание: " + output.Trim());
            }
            catch (Exception ex)
            {
                Logger.Warn("Не удалось отключить сторожевое задание: " + ex.Message);
            }
        }

        private static int RunTool(string file, string arguments, out string output)
        {
            ProcessStartInfo psi = new ProcessStartInfo(file, arguments);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;

            using (Process process = Process.Start(psi))
            {
                output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
                process.WaitForExit(60000);
                return process.ExitCode;
            }
        }
    }
}
