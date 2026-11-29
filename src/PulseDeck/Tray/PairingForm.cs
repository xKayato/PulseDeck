using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using PulseDeck.Pairing;

namespace PulseDeck.Tray
{
    /// <summary>Fenêtre « Connecter un téléphone » : QR Code (lien + token), adresse et PIN.</summary>
    public sealed class PairingForm : Form
    {
        private readonly PulseApp _app;
        private readonly PictureBox _qr = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, Dock = DockStyle.Fill, BackColor = Color.White };
        private readonly ComboBox _ips = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        private readonly Label _url = new Label { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
        private readonly Label _pin = new Label { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
        private readonly Label _warn = new Label
        {
            AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = Color.FromArgb(245, 166, 35), Visible = false,
        };

        public PairingForm(PulseApp app)
        {
            _app = app;
            Text = "PulseDeck — Connecter un téléphone";
            Icon = TrayContext.DrawIcon(Color.FromArgb(79, 140, 255));
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(400, 640);
            Font = new Font("Segoe UI", 10f);
            BackColor = Color.FromArgb(23, 26, 33);
            ForeColor = Color.FromArgb(232, 234, 240);
            _pin.Font = new Font("Segoe UI Semibold", 22f);
            _url.ForeColor = Color.FromArgb(160, 168, 186);

            var help = new Label
            {
                Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
                Text = "Scannez avec l'appareil photo du téléphone (même Wi-Fi que le PC).\nOu ouvrez l'adresse ci-dessous et saisissez le PIN.",
            };
            var copy = new Button { Text = "Copier le lien", Dock = DockStyle.Fill, FlatStyle = FlatStyle.System };
            copy.Click += (s, e) => { if (Current != null) Clipboard.SetText(Current.Url); };
            var regen = new Button { Text = "Nouveau PIN et token…", Dock = DockStyle.Fill, FlatStyle = FlatStyle.System };
            regen.Click += (s, e) =>
            {
                if (TrayContext.ConfirmRegenerate(this, _app)) Refresh(keepIp: true);
            };
            var close = new Button { Text = "Fermer", Dock = DockStyle.Fill, FlatStyle = FlatStyle.System, DialogResult = DialogResult.Cancel };
            CancelButton = close;

            var buttons = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3 };
            for (int i = 0; i < 3; i++) buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
            buttons.Controls.Add(copy, 0, 0);
            buttons.Controls.Add(regen, 1, 0);
            buttons.Controls.Add(close, 2, 0);

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(14) };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            layout.Controls.Add(help, 0, 0);
            layout.Controls.Add(_qr, 0, 1);
            layout.Controls.Add(_ips, 0, 2);
            layout.Controls.Add(_url, 0, 3);
            layout.Controls.Add(_pin, 0, 4);
            layout.Controls.Add(_warn, 0, 5);
            layout.Controls.Add(buttons, 0, 6);
            Controls.Add(layout);

            _ips.SelectedIndexChanged += (s, e) => Render();
            Refresh(keepIp: false);
        }

        private PairingLinks.Link[] _links = new PairingLinks.Link[0];
        private PairingLinks.Link Current => _ips.SelectedIndex >= 0 && _ips.SelectedIndex < _links.Length ? _links[_ips.SelectedIndex] : null;

        private void Refresh(bool keepIp)
        {
            string previous = Current?.Ip;
            _links = PairingLinks.Build(_app).ToArray();
            _ips.Items.Clear();
            foreach (var l in _links)
                _ips.Items.Add(l.Ip + (l.IsPublic ? "  (réseau Public : bloqué)" : l == _links.First() ? "  (interface principale)" : ""));
            int idx = keepIp ? Array.FindIndex(_links, l => l.Ip == previous) : 0;
            if (_links.Length > 0) _ips.SelectedIndex = Math.Max(0, idx);
            _ips.Visible = _links.Length > 1;
            Render();
        }

        private void Render()
        {
            _pin.Text = "PIN : " + _app.Config.Pin;
            var link = Current;
            if (link == null)
            {
                _qr.Image = null;
                _url.Text = "Aucun réseau local détecté (Wi-Fi ou Ethernet requis)";
                return;
            }
            _url.Text = link.PublicUrl;
            _warn.Text = link.IsPublic ? "⚠ " + PairingLinks.PublicWarning : "";
            _warn.Visible = link.IsPublic;
            var old = _qr.Image;
            _qr.Image = QrCode.EncodeText(link.Url, QrCode.Ecc.Medium).ToBitmap(8);
            old?.Dispose();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _qr.Image?.Dispose();
            base.Dispose(disposing);
        }
    }
}
