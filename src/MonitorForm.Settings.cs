using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;
using WinTimer = System.Windows.Forms.Timer;

// Ajustes dentro del panel lateral.
partial class MonitorForm
{
    void OpenSettings()
    {
        try { if (!popup.IsOpen || popup.Key != "neo") TogglePanel("neo"); }
        catch (Exception ex) { Program.LogError(ex); }
    }

    void ShowSettingsImage()
    {
        if (settings != null && (settings.IsDisposed || settingsLight != lightTheme || settings.Size != SettingsSize())) { if (!settings.IsDisposed) settings.Close(); settings = null; }
        if (settings == null)
        {
            settingsLight = lightTheme;
            settings = new SettingsForm(lightTheme, SettingsSize(), () => { refreshCalendar = refreshJira = refreshRepos = true; Frame(); },
                () => BeginInvoke((Action)(() => { settings.Close(); settings = null; ShowSettingsImage(); PlaceSettings(); })));
        }
        settings.Renew(true);
        SetBody(settings.Picture());
    }

    void SetBody(Bitmap image)
    {
        if (popup.BodyImage != null) popup.BodyImage.Dispose();
        popup.BodyImage = image;
        popup.Touch();
    }

    // El panel terminó de moverse (o cambió de ancho).
    void PlaceSettings()
    {
        if (popup.Key != "neo") return;
        if (settings == null || settings.IsDisposed || settings.Size != SettingsSize()) ShowSettingsImage();
        settings.Location = new Point(popup.Left, popup.Top + popup.HeaderHeight);
        if (!settings.Visible) settings.Show();
        settings.Scrolled = on => { popup.BodyScrolled = on; popup.Touch(); };
        popup.Over = settings.Handle;
        Native.KeepOnTop(settings.Handle);
    }

    // Se va a otro panel o se cierra: queda su imagen, por si hay que animarla, y la ventana se guarda.
    void ParkSettings(bool image)
    {
        popup.Over = IntPtr.Zero;
        popup.BodyScrolled = false;
        if (settings == null || settings.IsDisposed || !settings.Visible) return;
        if (image) SetBody(settings.Picture());
        settings.Park();
    }

    // En Ajustes un clic activa ventanas de la propia app (la de los controles, sus menús, sus tooltips): no es irse a otra.
    bool SettingsHolds(IntPtr foreground) { return SettingsBusy || SettingsOpen && Native.IsOurs(foreground); }

}
