using System;
using System.ServiceProcess;
using System.Threading;

namespace UsbGuard
{
    /// <summary>
    /// Служба Windows (LocalSystem). Именно она применяет политику и постоянно
    /// контролирует, чтобы её никто не «откатил».
    /// </summary>
    internal sealed class GuardService : ServiceBase
    {
        private Thread _loop;
        private ManualResetEvent _stopEvent;
        private IpcServer _server;

        public GuardService()
        {
            ServiceName = Installer.ServiceName;
            CanStop = true;
            CanShutdown = true;
            CanPauseAndContinue = false;
            AutoLog = true;
        }

        protected override void OnStart(string[] args)
        {
            Logger.Info("Служба запускается.");
            _stopEvent = new ManualResetEvent(false);

            try
            {
                SecurityHelper.HardenInstallFolder(Installer.InstallDir);
                SecurityHelper.HardenDataFolder(Logger.LogDirectory);
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }

            bool blocked = StateStore.IsBlocked();
            Logger.Info("Текущий режим: " + (blocked ? "БЛОКИРОВКА" : "РАЗРЕШЕНО"));
            UsbPolicy.EnforceSafe(blocked, true);

            _loop = new Thread(EnforceLoop);
            _loop.IsBackground = true;
            _loop.Name = "UsbGuard.Enforce";
            _loop.Start();

            _server = new IpcServer(HandleCommand);
            _server.Start();
        }

        protected override void OnStop()
        {
            Logger.Info("Служба останавливается.");
            if (_stopEvent != null) _stopEvent.Set();
            if (_server != null) _server.Stop();
            try { if (_loop != null) _loop.Join(5000); } catch { }
        }

        protected override void OnShutdown()
        {
            OnStop();
            base.OnShutdown();
        }

        private void EnforceLoop()
        {
            int tick = 0;
            while (!_stopEvent.WaitOne(2000))
            {
                tick++;
                try
                {
                    bool blocked = StateStore.IsBlocked();
                    // Пока накопители разрешены, устройства вручную не трогаем:
                    // проход по устройствам нужен только для блокировки.
                    UsbPolicy.EnforceSafe(blocked, blocked);
                }
                catch (Exception ex)
                {
                    Logger.Error(ex);
                }

                if (tick % 150 == 0)
                {
                    try
                    {
                        SecurityHelper.HardenInstallFolder(Installer.InstallDir);
                        SecurityHelper.HardenDataFolder(Logger.LogDirectory);
                    }
                    catch (Exception ex)
                    {
                        Logger.Error(ex);
                    }
                }
            }
        }

        private string HandleCommand(string command)
        {
            try
            {
                switch (command)
                {
                    case IpcProtocol.Ping:
                        return IpcProtocol.Ok + " PONG";

                    case IpcProtocol.Status:
                        return IpcProtocol.Ok + " " + (StateStore.IsBlocked() ? "BLOCKED" : "ALLOWED");

                    case IpcProtocol.Block:
                        return ApplyState(true);

                    case IpcProtocol.Unblock:
                        return ApplyState(false);

                    default:
                        return IpcProtocol.Err + " UNKNOWN";
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
                return IpcProtocol.Err + " " + ex.Message.Replace('\r', ' ').Replace('\n', ' ');
            }
        }

        private string ApplyState(bool blocked)
        {
            if (blocked && UsbPolicy.IsBootFromUsb())
                return IpcProtocol.Err + " BOOT_FROM_USB";

            StateStore.SetBlocked(blocked);
            UsbDevices.Forget();
            UsbPolicy.Enforce(blocked, true);
            Logger.Info(blocked ? "Пользователь включил блокировку." : "Пользователь снял блокировку.");
            return IpcProtocol.Ok + " " + (blocked ? "BLOCKED" : "ALLOWED");
        }
    }

    internal static class Cli
    {
        public static int SetState(bool block)
        {
            ConsoleHelper.Attach();
            if (!SecurityHelper.IsAdministrator())
            {
                ConsoleHelper.Error("Требуются права администратора.");
                return 5;
            }

            try
            {
                if (!Installer.ServiceRunning()) Installer.StartService();

                string reply = IpcClient.Send(block ? IpcProtocol.Block : IpcProtocol.Unblock, 20000);
                if (reply == null)
                {
                    ConsoleHelper.Error("Служба «" + Installer.Brand + "» не отвечает.");
                    return 2;
                }
                if (reply.StartsWith(IpcProtocol.Err))
                {
                    if (reply.IndexOf("BOOT_FROM_USB", StringComparison.Ordinal) >= 0)
                        ConsoleHelper.Error("Windows загружена с USB-накопителя — блокировка запрещена.");
                    else
                        ConsoleHelper.Error(reply);
                    return 3;
                }

                ConsoleHelper.Info(block ? "USB-накопители заблокированы." : "USB-накопители разрешены.");
                return 0;
            }
            catch (Exception ex)
            {
                ConsoleHelper.Error(ex.Message);
                return 1;
            }
        }

        public static int PrintStatus()
        {
            ConsoleHelper.Attach();
            bool installed = Installer.ServiceExists();
            ConsoleHelper.Info("Служба установлена: " + (installed ? "да" : "нет"));
            if (!installed) return 0;

            ConsoleHelper.Info("Служба: " + Installer.GetServiceStateText());
            string reply = IpcClient.Send(IpcProtocol.Status, 3000);
            if (reply == null)
            {
                ConsoleHelper.Info("Ответ от службы: нет (служба не запущена или не отвечает)");
                return 0;
            }
            ConsoleHelper.Info("USB-накопители: " +
                (reply.IndexOf("BLOCKED", StringComparison.OrdinalIgnoreCase) >= 0 ? "ЗАБЛОКИРОВАНЫ" : "РАЗРЕШЕНЫ"));
            return 0;
        }
    }
}
