using System;
using System.ServiceProcess;
using System.Windows.Forms;

namespace UsbGuard
{
    internal static class Program
    {
        private const string Usage =
            "USBDRIVE (OFF\\ON) - блокировка USB-накопителей (мыши, клавиатуры и веб-камеры работают)\r\n" +
            "\r\n" +
            "  UsbGuard.exe              графический интерфейс (требует прав администратора)\r\n" +
            "  --install                 установить службу и защиту\r\n" +
            "  --uninstall               удалить службу и снять блокировку\r\n" +
            "  --disable-service         остановить службу и снять с автозапуска\r\n" +
            "  --enable-service          включить службу обратно\r\n" +
            "  --repair                  восстановить службу и политику\r\n" +
            "  --block                   заблокировать USB-накопители\r\n" +
            "  --unblock                 разрешить USB-накопители\r\n" +
            "  --status                  показать состояние\r\n" +
            "  --service                 внутренний режим службы Windows\r\n";

        [STAThread]
        private static int Main(string[] args)
        {
            string mode = args.Length > 0 ? args[0].TrimStart('-', '/').ToLowerInvariant() : string.Empty;

            switch (mode)
            {
                case "service":
                    ServiceBase.Run(new GuardService());
                    return 0;
                case "install":
                    return Installer.Install();
                case "uninstall":
                    return Installer.Uninstall();
                case "repair":
                    return Installer.Repair();
                case "disable-service":
                    return Installer.DisableService();
                case "enable-service":
                    return Installer.EnableService();
                case "block":
                    return Cli.SetState(true);
                case "unblock":
                    return Cli.SetState(false);
                case "status":
                    return Cli.PrintStatus();
                case "help":
                case "h":
                case "?":
                    ConsoleHelper.Attach();
                    ConsoleHelper.Info(Usage);
                    return 0;
            }

            if (!SecurityHelper.IsAdministrator())
            {
                SecurityHelper.RelaunchElevated();
                return 0;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
            return 0;
        }
    }
}
