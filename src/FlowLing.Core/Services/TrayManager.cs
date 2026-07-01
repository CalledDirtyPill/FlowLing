using System.Drawing;
using System.Windows.Forms;

namespace FlowLing.Core.Services;

public class TrayManager : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _contextMenu;
    private readonly Icon _icon;
    private readonly bool _ownsIcon;
    private readonly Func<string, string> _strings;
    private readonly ToolStripMenuItem _openItem;
    private readonly ToolStripMenuItem _toggleItem;
    private readonly ToolStripMenuItem _exitItem;

    public event EventHandler? MainPanelRequested;
    public event EventHandler? TranslationModeToggled;
    public event EventHandler? ExitRequested;

    public bool IsTranslationMode { get; private set; }
    public string OpenMainPanelText => _openItem.Text ?? string.Empty;
    public string TranslationModeText => _toggleItem.Text ?? string.Empty;
    public string ExitText => _exitItem.Text ?? string.Empty;

    public TrayManager(Icon? icon, Func<string, string> strings)
    {
        _icon = icon ?? SystemIcons.Application;
        _ownsIcon = icon != null;
        _strings = strings ?? throw new ArgumentNullException(nameof(strings));
        _contextMenu = new ContextMenuStrip();
        _openItem = new ToolStripMenuItem("", null, (_, _) => MainPanelRequested?.Invoke(this, EventArgs.Empty));
        _toggleItem = new ToolStripMenuItem("", null, (_, _) =>
        {
            TranslationModeToggled?.Invoke(this, EventArgs.Empty);
        });
        _exitItem = new ToolStripMenuItem("", null, (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty));

        _contextMenu.Items.Add(_openItem);
        _contextMenu.Items.Add(_toggleItem);
        _contextMenu.Items.Add(new ToolStripSeparator());
        _contextMenu.Items.Add(_exitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = _icon,
            Text = "FlowLing",
            ContextMenuStrip = _contextMenu,
            Visible = true
        };

        _notifyIcon.DoubleClick += (_, _) => MainPanelRequested?.Invoke(this, EventArgs.Empty);
        RefreshText();
    }

    public void SetTranslationModeState(bool isActive)
    {
        IsTranslationMode = isActive;
        _toggleItem.Text = _strings(isActive
            ? "Tray.TranslationModeOn"
            : "Tray.TranslationModeOff");
    }

    public void RefreshText()
    {
        _openItem.Text = _strings("Tray.OpenMainPanel");
        _exitItem.Text = _strings("Tray.Exit");
        SetTranslationModeState(IsTranslationMode);
    }

    public void ShowBalloonTip(string title, string text, ToolTipIcon icon = ToolTipIcon.Info)
    {
        _notifyIcon.ShowBalloonTip(3000, title, text, icon);
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        if (_ownsIcon)
            _icon.Dispose();
        _contextMenu.Dispose();
    }

}
