using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static class Pointer
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateCursor(IntPtr instance, int x, int y, int width, int height, byte[] andMask, byte[] xorMask);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetSystemCursor(IntPtr cursor, uint id);
    [DllImport("user32.dll")]
    internal static extern bool DestroyCursor(IntPtr cursor);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, IntPtr value, uint flags);

    internal static Bitmap Render(string symbol)
    {
        if (String.IsNullOrWhiteSpace(symbol) || StringInfo.ParseCombiningCharacters(symbol).Length != 1 || Char.IsControl(symbol, 0))
            throw new ArgumentException("Введите один видимый символ.");
        Size size = SystemInformation.CursorSize;
        using (GraphicsPath path = new GraphicsPath())
        using (Font font = new Font("Segoe UI Symbol", 48))
        {
            path.AddString(symbol, font.FontFamily, 0, 64, Point.Empty, StringFormat.GenericTypographic);
            RectangleF bounds = path.GetBounds();
            if (bounds.Width <= 0 || bounds.Height <= 0)
                throw new ArgumentException("Выберите символ с видимым контуром.");
            float scale = Math.Min((size.Width - 4) / bounds.Width, (size.Height - 4) / bounds.Height);
            using (Matrix fit = new Matrix(scale, 0, 0, scale,
                size.Width / 2f - (bounds.Left + bounds.Width / 2) * scale,
                size.Height / 2f - (bounds.Top + bounds.Height / 2) * scale))
                path.Transform(fit);
            Bitmap bitmap = new Bitmap(size.Width, size.Height);
            using (Graphics g = Graphics.FromImage(bitmap))
            using (Pen outline = new Pen(Color.White, 2))
            {
                outline.LineJoin = LineJoin.Round;
                g.DrawPath(outline, path);
                g.FillPath(Brushes.Black, path);
            }
            return bitmap;
        }
    }

    internal static IntPtr Create(Bitmap bitmap)
    {
        int stride = ((bitmap.Width + 15) / 16) * 2;
        byte[] andMask = new byte[stride * bitmap.Height];
        byte[] xorMask = new byte[andMask.Length];
        for (int y = 0; y < bitmap.Height; y++)
            for (int x = 0; x < bitmap.Width; x++)
            {
                Color p = bitmap.GetPixel(x, y);
                int offset = y * stride + x / 8;
                byte bit = (byte)(128 >> (x % 8));
                if (p.A < 128) andMask[offset] |= bit;
                else if (p.R >= 128) xorMask[offset] |= bit;
            }
        IntPtr cursor = CreateCursor(IntPtr.Zero, bitmap.Width / 2, bitmap.Height / 2,
                                     bitmap.Width, bitmap.Height, andMask, xorMask);
        if (cursor == IntPtr.Zero) throw new Win32Exception();
        return cursor;
    }

    internal static void Apply(Bitmap bitmap)
    {
        if (!SetSystemCursor(Create(bitmap), 32512)) throw new Win32Exception();
    }

    internal static void Restore()
    {
        if (!SystemParametersInfo(0x0057, 0, IntPtr.Zero, 0)) throw new Win32Exception();
    }
}

internal sealed class MainWindow : Form
{
    private readonly TextBox symbol = new TextBox();
    private readonly PictureBox preview = new PictureBox();
    private readonly Button apply = new Button();
    private readonly Label status = new Label();
    private bool active;

    internal MainWindow()
    {
        Text = "Any Cursor";
        Font = new Font("Segoe UI", 10);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(420, 225);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Label caption = new Label { Text = "Символ вместо стрелки", AutoSize = true, Location = new Point(20, 17) };
        caption.Font = new Font(Font, FontStyle.Bold);
        symbol.SetBounds(20, 55, 185, 32);
        symbol.AccessibleName = "Символ";
        symbol.MaxLength = 32;
        preview.SetBounds(223, 48, 174, 54);
        preview.BackColor = Color.LightSteelBlue;
        preview.SizeMode = PictureBoxSizeMode.CenterImage;
        apply.Text = "Применить";
        apply.SetBounds(20, 125, 155, 36);
        Button restore = new Button { Text = "Вернуть стрелку" };
        restore.SetBounds(187, 125, 210, 36);
        status.SetBounds(20, 174, 380, 48);
        Controls.AddRange(new Control[] { caption, symbol, preview, apply, restore, status });
        symbol.TextChanged += delegate { RefreshPreview(); };
        apply.Click += delegate {
            try { Pointer.Apply((Bitmap)preview.Image); active = true; status.Text = "Символ применён. Точка щелчка — в центре."; }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        restore.Click += delegate { ResetPointer(); };
        FormClosing += delegate(object sender, FormClosingEventArgs e) {
            if (active && !ResetPointer() && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
        };
        AcceptButton = apply;
        symbol.Text = "★";
        symbol.SelectAll();
    }

    private void RefreshPreview()
    {
        Image old = preview.Image;
        preview.Image = null;
        if (old != null) old.Dispose();
        try
        {
            preview.Image = Pointer.Render(symbol.Text);
            status.Text = "Точка щелчка — в центре символа.";
        }
        catch (ArgumentException ex) { status.Text = ex.Message; }
        apply.Enabled = preview.Image != null;
    }

    private bool ResetPointer()
    {
        try { Pointer.Restore(); active = false; status.Text = "Схема указателей Windows восстановлена."; return true; }
        catch (Win32Exception ex) { status.Text = ex.Message; return false; }
    }

    [STAThread]
    private static void Main()
    {
        bool first;
        using (Mutex instance = new Mutex(true, "Local\\AnyCursor.gmdbx", out first))
        {
            if (!first) { MessageBox.Show("Any Cursor уже открыт.", "Any Cursor"); return; }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainWindow());
        }
    }
}
