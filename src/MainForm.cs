using System;
using System.Drawing;
using System.Windows.Forms;

namespace UsbGuard
{
    internal sealed class MainForm : Form
    {
        private Label _statusValue;
        private Label _statusDetail;
        private Panel _statusPanel;
        private Button _btnToggle;
        private Label _serviceInfo;
        private Label _hint;
        private Timer _timer;
        private bool _busy;
        private bool _blocked;
        private volatile bool _refreshing;
        private volatile bool _closing;

        private const string EnableText = "Включить блокировку USB-накопителей";
        private const string DisableText = "Выключить блокировку USB-накопителей";

        private static readonly Color HeaderColor = Color.FromArgb(31, 58, 95);
        private static readonly Color BlockedColor = Color.FromArgb(176, 42, 42);
        private static readonly Color AllowedColor = Color.FromArgb(24, 121, 78);
        private static readonly Color UnknownColor = Color.FromArgb(120, 120, 120);

        public MainForm()
        {
            Text = Installer.Brand + " — блокировка USB-накопителей";
            ClientSize = new Size(640, 418);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9f);
            BackColor = Color.White;

            BuildUi();

            _timer = new Timer();
            _timer.Interval = 2000;
            _timer.Tick += delegate { RefreshStatusAsync(); };
            _timer.Start();

            Shown += delegate { RefreshStatusAsync(); };
            FormClosing += delegate { _closing = true; };
            FormClosed += delegate
            {
                _closing = true;
                _timer.Stop();
                _timer.Dispose();
            };
        }

        private void BuildUi()
        {
            Panel header = new Panel();
            header.Bounds = new Rectangle(0, 0, 640, 84);
            header.BackColor = HeaderColor;
            Controls.Add(header);

            Label title = new Label();
            title.Text = Installer.Brand;
            title.ForeColor = Color.White;
            title.Font = new Font("Segoe UI", 19f, FontStyle.Bold);
            title.AutoSize = true;
            title.Location = new Point(24, 14);
            header.Controls.Add(title);

            Label subtitle = new Label();
            subtitle.Text = "Контроль USB-накопителей • мыши, клавиатуры и веб-камеры работают";
            subtitle.ForeColor = Color.FromArgb(200, 214, 232);
            subtitle.Font = new Font("Segoe UI", 9f);
            subtitle.AutoSize = true;
            subtitle.Location = new Point(26, 54);
            header.Controls.Add(subtitle);

            _statusPanel = new Panel();
            _statusPanel.Bounds = new Rectangle(24, 104, 592, 104);
            _statusPanel.BackColor = Color.FromArgb(245, 246, 248);
            _statusPanel.BorderStyle = BorderStyle.FixedSingle;
            Controls.Add(_statusPanel);

            _statusValue = new Label();
            _statusValue.Text = "ПРОВЕРКА...";
            _statusValue.Font = new Font("Segoe UI", 17f, FontStyle.Bold);
            _statusValue.ForeColor = UnknownColor;
            _statusValue.AutoSize = true;
            _statusValue.Location = new Point(18, 16);
            _statusPanel.Controls.Add(_statusValue);

            _statusDetail = new Label();
            _statusDetail.Text = "";
            _statusDetail.Font = new Font("Segoe UI", 8.25f);
            _statusDetail.ForeColor = Color.FromArgb(70, 70, 70);
            _statusDetail.Bounds = new Rectangle(18, 56, 556, 42);
            _statusPanel.Controls.Add(_statusDetail);

            // Одна кнопка: включает блокировку вместе со службой и выключает их обратно.
            _btnToggle = new Button();
            _btnToggle.Text = EnableText;
            _btnToggle.Bounds = new Rectangle(24, 228, 592, 50);
            _btnToggle.FlatStyle = FlatStyle.System;
            _btnToggle.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            _btnToggle.Enabled = false; // до первого опроса состояние неизвестно
            _btnToggle.Click += delegate { ToggleBlocking(); };
            Controls.Add(_btnToggle);

            _hint = new Label();
            _hint.Bounds = new Rectangle(26, 292, 592, 56);
            _hint.ForeColor = Color.FromArgb(80, 80, 80);
            _hint.Text =
                "Блокируются только устройства хранения: флешки, карты памяти и внешние USB-диски. " +
                "Мыши, клавиатуры, веб-камеры, принтеры и звуковые карты работают. " +
                "Одна кнопка запускает службу защиты и включает блокировку, а повторное нажатие " +
                "снимает блокировку и останавливает службу.";
            Controls.Add(_hint);

            _serviceInfo = new Label();
            _serviceInfo.Bounds = new Rectangle(26, 354, 420, 20);
            _serviceInfo.AutoSize = true;
            _serviceInfo.Font = new Font("Segoe UI", 8.25f);
            _serviceInfo.ForeColor = Color.FromArgb(90, 90, 90);
            _serviceInfo.Text = "Служба: проверка...";
            Controls.Add(_serviceInfo);

            Label footer = new Label();
            footer.Bounds = new Rectangle(26, 374, 420, 20);
            footer.ForeColor = Color.FromArgb(130, 130, 130);
            footer.Font = new Font("Segoe UI", 8f);
            footer.Text = "Журнал работы: %ProgramData%\\UsbGuard\\usbguard.log";
            Controls.Add(footer);

            Label email = new Label();
            email.Bounds = new Rectangle(466, 374, 150, 36);
            email.ForeColor = Color.FromArgb(110, 110, 110);
            email.Font = new Font("Segoe UI", 8f);
            email.TextAlign = ContentAlignment.TopRight;
            email.Text = "github.com/Zverandr\r\n2026 ZverA Soft";
            Controls.Add(email);
        }

        // ------------------------------------------------------------------ кнопка-переключатель

        private void ToggleBlocking()
        {
            if (_busy) return;

            bool block = !_blocked;

            if (!block)
            {
                DialogResult answer = MessageBox.Show(this,
                    "Выключить блокировку?\r\n\r\n" +
                    "• USB-накопители будут разблокированы;\r\n" +
                    "• служба защиты будет остановлена и снята с автозапуска;\r\n" +
                    "• сторожевое задание будет отключено.\r\n\r\n" +
                    "Контроль USB-накопителей прекратится до повторного включения.",
                    Installer.Brand, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);

                if (answer != DialogResult.Yes) return;
            }

            _busy = true;
            _btnToggle.Enabled = false;
            Cursor = Cursors.WaitCursor;
            try
            {
                string error = block ? EnableBlocking() : DisableBlocking();
                if (error != null)
                    MessageBox.Show(this, error, Installer.Brand, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, Installer.Brand, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                _busy = false;
                Cursor = Cursors.Default;
                _btnToggle.Enabled = true;
                RefreshStatusAsync();
            }
        }

        /// <summary>Включение: установка (если нужно), запуск службы и только затем блокировка.</summary>
        private string EnableBlocking()
        {
            if (!Installer.ServiceExists())
            {
                int installCode = Installer.Install();
                if (installCode != 0)
                    return "Не удалось установить службу защиты (код " + installCode + ").\r\n" +
                        "Подробности: %ProgramData%\\UsbGuard\\usbguard.log";
            }

            if (Installer.GetServiceStartType() == Installer.StartDisabled)
            {
                int code = Installer.EnableService();
                if (code != 0)
                    return "Не удалось включить службу (код " + code + ").\r\n" +
                        "Подробности: %ProgramData%\\UsbGuard\\usbguard.log";
            }
            else if (!Installer.ServiceRunning())
            {
                Installer.StartService();
            }

            string reply = IpcClient.Send(IpcProtocol.Block, 25000);
            if (reply == null)
                return "Служба «" + Installer.Brand + "» не отвечает.\r\n" +
                    "Попробуйте ещё раз или выполните UsbGuard.exe --repair от имени администратора.";

            if (reply.StartsWith(IpcProtocol.Err))
            {
                if (reply.IndexOf("BOOT_FROM_USB", StringComparison.Ordinal) >= 0)
                    return "Windows загружена с USB-накопителя. Блокировка отключит систему, поэтому действие запрещено.";
                return "Служба вернула ошибку: " + reply;
            }

            _blocked = true;
            return null;
        }

        /// <summary>Выключение: сначала снятие блокировки, затем остановка службы.</summary>
        private string DisableBlocking()
        {
            if (!Installer.ServiceExists()) return null;

            int code = Installer.DisableService();
            if (code != 0)
                return "Не удалось выключить блокировку (код " + code + ").\r\n" +
                    "Подробности: %ProgramData%\\UsbGuard\\usbguard.log";

            _blocked = false;
            return null;
        }

        // ------------------------------------------------------------------ состояние

        private sealed class StatusSnapshot
        {
            public bool Installed;
            public bool Running;
            public int StartType;
            public string StateText;
            public string Reply;
        }

        /// <summary>Опрос службы выполняется в фоновом потоке, чтобы окно не подвисало.</summary>
        private void RefreshStatusAsync()
        {
            if (_closing || _refreshing || !IsHandleCreated) return;
            _refreshing = true;

            System.Threading.Thread thread = new System.Threading.Thread(RefreshWorker);
            thread.IsBackground = true;
            thread.Name = "UsbGuard.UiStatus";
            thread.Start();
        }

        private void RefreshWorker()
        {
            StatusSnapshot snapshot = new StatusSnapshot();
            try
            {
                snapshot.Installed = Installer.ServiceExists();
                if (snapshot.Installed)
                {
                    snapshot.StartType = Installer.GetServiceStartType();
                    snapshot.StateText = Installer.GetServiceStateText();
                    snapshot.Running = Installer.ServiceRunning();
                    // Если служба не запущена, канал не трогаем — иначе ждём таймаут впустую.
                    if (snapshot.Running)
                        snapshot.Reply = IpcClient.Send(IpcProtocol.Status, 1500);
                }
            }
            catch
            {
            }
            finally
            {
                _refreshing = false;
            }

            if (_closing || !IsHandleCreated) return;
            try
            {
                BeginInvoke(new Action<StatusSnapshot>(ApplyStatus), snapshot);
            }
            catch
            {
            }
        }

        private void ApplyStatus(StatusSnapshot snapshot)
        {
            if (_closing || _busy || snapshot == null) return;

            if (!snapshot.Installed)
            {
                _blocked = false;
                SetStatus("ЗАЩИТА НЕ УСТАНОВЛЕНА", UnknownColor,
                    "Служба не найдена. Нажмите «Включить блокировку» — программа установит и запустит службу.");
                _serviceInfo.Text = "Служба: не установлена";
                ApplyToggle(true);
                return;
            }

            bool disabled = snapshot.StartType == Installer.StartDisabled;
            _serviceInfo.Text = "Служба: " + snapshot.StateText;

            string reply = snapshot.Reply;
            if (reply == null)
            {
                _blocked = false;
                SetStatus(disabled ? "СЛУЖБА ОТКЛЮЧЕНА" : "СЛУЖБА НЕ ОТВЕЧАЕТ",
                    disabled ? UnknownColor : Color.FromArgb(196, 120, 20),
                    disabled
                        ? "Служба остановлена и снята с автозапуска: USB-накопители не контролируются. Нажмите «Включить блокировку», чтобы вернуть защиту."
                        : "Служба установлена, но не отвечает. Нажмите «Включить блокировку» или выполните UsbGuard.exe --repair от имени администратора.");
                ApplyToggle(true);
                return;
            }

            bool blocked = reply.IndexOf("BLOCKED", StringComparison.OrdinalIgnoreCase) >= 0;
            _blocked = blocked;

            if (blocked)
            {
                SetStatus("USB-НАКОПИТЕЛИ ЗАБЛОКИРОВАНЫ", BlockedColor,
                    "Флешки, карты памяти и внешние USB-диски отключены. Периферия (мышь, клавиатура, веб-камера) работает нормально.");
            }
            else
            {
                SetStatus("USB-НАКОПИТЕЛИ РАЗРЕШЕНЫ", AllowedColor,
                    "Подключение USB-накопителей не ограничено. Нажмите «Включить блокировку», чтобы запретить их.");
            }

            ApplyToggle(true);
        }

        private void ApplyToggle(bool enabled)
        {
            _btnToggle.Text = _blocked ? DisableText : EnableText;
            _btnToggle.Enabled = enabled;
        }

        private void SetStatus(string text, Color color, string detail)
        {
            _statusValue.Text = text;
            _statusValue.ForeColor = color;
            _statusDetail.Text = detail;
        }
    }
}
