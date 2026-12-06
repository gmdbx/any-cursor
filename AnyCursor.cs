using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Text;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static class Pointer
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImage(IntPtr instance, string file, uint type, int width, int height, uint flags);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetSystemCursor(IntPtr cursor, uint id);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, IntPtr value, uint flags);

    internal static Bitmap[] Render(string symbol, int size, Color fill, bool outlined, Color edge, int count)
    {
        if (String.IsNullOrWhiteSpace(symbol) || StringInfo.ParseCombiningCharacters(symbol).Length != 1 || Char.IsControl(symbol, 0))
            throw new ArgumentException("Введите один видимый символ.");
        using (GraphicsPath path = new GraphicsPath())
        using (Font font = new Font("Segoe UI Symbol", 48))
        using (Brush brush = new SolidBrush(fill))
        {
            path.AddString(symbol, font.FontFamily, 0, 64, Point.Empty, StringFormat.GenericTypographic);
            RectangleF bounds = path.GetBounds();
            if (bounds.Width <= 0 || bounds.Height <= 0)
                throw new ArgumentException("Выберите символ с видимым контуром.");
            float stroke = Math.Max(2, size / 16f);
            float span = Math.Max(bounds.Width, bounds.Height);
            float scale = (size - (outlined ? stroke : 0) - 2) / span;
            return RenderFrames(size, count, delegate(Graphics g) {
                g.ScaleTransform(scale, scale);
                g.TranslateTransform(-bounds.Left - bounds.Width / 2, -bounds.Top - bounds.Height / 2);
                if (outlined)
                {
                    using (Pen scaledPen = new Pen(edge, stroke / scale))
                    {
                        scaledPen.LineJoin = LineJoin.Round;
                        g.DrawPath(scaledPen, path);
                    }
                }
                g.FillPath(brush, path);
            });
        }
    }

    internal static Bitmap LoadPng(string file)
    {
        using (Image image = Image.FromFile(file))
        {
            if (image.RawFormat.Guid != ImageFormat.Png.Guid)
                throw new ArgumentException("Выберите изображение в формате PNG.");
            // Keep only the resolution needed at the largest supported cursor size.
            float scale = Math.Min(1f, 136f / Math.Max(image.Width, image.Height));
            int width = Math.Max(1, (int)Math.Round(image.Width * scale));
            int height = Math.Max(1, (int)Math.Round(image.Height * scale));
            Bitmap source = new Bitmap(width, height);
            using (Graphics g = Graphics.FromImage(source))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(image, new Rectangle(0, 0, width, height), 0, 0, image.Width, image.Height, GraphicsUnit.Pixel);
            }
            return source;
        }
    }

    internal static Bitmap[] RenderPng(Bitmap image, int size, int count)
    {
        float scale = (float)size / Math.Max(image.Width, image.Height);
        float width = image.Width * scale;
        float height = image.Height * scale;
        return RenderFrames(size, count, delegate(Graphics g) {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(image, new RectangleF(-width / 2, -height / 2, width, height),
                        new RectangleF(0, 0, image.Width, image.Height), GraphicsUnit.Pixel);
        });
    }

    private static Bitmap[] RenderFrames(int size, int count, Action<Graphics> draw)
    {
        int canvas = count == 1 ? size : (int)Math.Ceiling(size * Math.Sqrt(2));
        Bitmap[] frames = new Bitmap[count];
        for (int i = 0; i < count; i++)
        {
            frames[i] = new Bitmap(canvas, canvas);
            using (Graphics g = Graphics.FromImage(frames[i]))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TranslateTransform(canvas / 2f, canvas / 2f);
                g.RotateTransform(360f * i / count);
                draw(g);
            }
        }
        return frames;
    }

    // CUR directory followed by one 32-bit DIB with a bottom-up alpha channel and AND mask.
    private static byte[] CursorFile(Bitmap bitmap)
    {
        int n = bitmap.Width;
        int stride = ((n + 31) / 32) * 4;
        byte[] mask = new byte[n * stride];
        using (MemoryStream stream = new MemoryStream())
        using (BinaryWriter w = new BinaryWriter(stream))
        {
            w.Write((ushort)0); w.Write((ushort)2); w.Write((ushort)1);
            w.Write((byte)n); w.Write((byte)n); w.Write((ushort)0);
            w.Write((ushort)(n / 2)); w.Write((ushort)(n / 2));
            w.Write(40 + n * n * 4 + mask.Length); w.Write(22);
            w.Write(40); w.Write(n); w.Write(n * 2); w.Write((ushort)1); w.Write((ushort)32);
            w.Write(new byte[24]);
            BitmapData data = bitmap.LockBits(new Rectangle(0, 0, n, n), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte[] pixels = new byte[n * 4];
                for (int row = 0; row < n; row++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, (n - 1 - row) * data.Stride), pixels, 0, pixels.Length);
                    w.Write(pixels);
                    for (int x = 0; x < n; x++)
                        if (pixels[4 * x + 3] == 0) mask[row * stride + x / 8] |= (byte)(128 >> (x % 8));
                }
            }
            finally { bitmap.UnlockBits(data); }
            w.Write(mask);
            return stream.ToArray();
        }
    }

    private static void Chunk(BinaryWriter w, string name, byte[] payload)
    {
        w.Write(Encoding.ASCII.GetBytes(name));
        w.Write(payload.Length);
        w.Write(payload);
        if ((payload.Length & 1) != 0) w.Write((byte)0);
    }

    private static byte[] AnimatedFile(Bitmap[] frames, int ticks)
    {
        using (MemoryStream body = new MemoryStream())
        using (BinaryWriter riff = new BinaryWriter(body))
        using (MemoryStream list = new MemoryStream())
        using (BinaryWriter icons = new BinaryWriter(list))
        using (MemoryStream file = new MemoryStream())
        using (BinaryWriter output = new BinaryWriter(file))
        {
            riff.Write(Encoding.ASCII.GetBytes("ACON"));
            using (MemoryStream header = new MemoryStream())
            using (BinaryWriter h = new BinaryWriter(header))
            {
                foreach (int value in new int[] {36, frames.Length, frames.Length, 0, 0, 0, 0, ticks, 1})
                    h.Write(value);
                Chunk(riff, "anih", header.ToArray());
            }
            icons.Write(Encoding.ASCII.GetBytes("fram"));
            foreach (Bitmap frame in frames) Chunk(icons, "icon", CursorFile(frame));
            Chunk(riff, "LIST", list.ToArray());
            Chunk(output, "RIFF", body.ToArray());
            return file.ToArray();
        }
    }

    internal static void Apply(Bitmap[] frames, int ticks)
    {
        bool animated = frames.Length > 1;
        string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + (animated ? ".ani" : ".cur"));
        try
        {
            File.WriteAllBytes(file, animated ? AnimatedFile(frames, ticks) : CursorFile(frames[0]));
            int n = frames[0].Width;
            IntPtr cursor = LoadImage(IntPtr.Zero, file, 2, n, n, 0x10);
            if (cursor == IntPtr.Zero || !SetSystemCursor(cursor, 32512)) throw new Win32Exception();
        }
        finally { File.Delete(file); }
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

    private readonly NumericUpDown size = new NumericUpDown { Minimum = 12, Maximum = 96, Value = 32 };
    private readonly NumericUpDown speed = new NumericUpDown { Minimum = 5, Maximum = 120, Value = 30, Increment = 5 };
    private readonly CheckBox outline = new CheckBox { Text = "Обводка", Checked = true };
    private readonly CheckBox rotate = new CheckBox { Text = "Вращение" };
    private readonly Button fill = new Button { AccessibleName = "Цвет символа" };
    private readonly Button edge = new Button { AccessibleName = "Цвет обводки" };
    private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 16 };
    private readonly Stopwatch clock = new Stopwatch();
    private Bitmap[] frames = new Bitmap[0];
    private int ticks;
    private Bitmap png;
    private readonly Button useSymbol = new Button { Text = "К символу" };

    internal MainWindow()
    {
        Text = "Any Cursor";
        Font = new Font("Segoe UI", 10);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(530, 405);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Button open = new Button { Text = "Открыть PNG…" };
        Place(open, 20, 267, 155);
        Place(useSymbol, 185, 267, 125);
        open.Click += delegate { ChoosePng(); };
        useSymbol.Click += delegate { png.Dispose(); png = null; RefreshPreview(); };
        Field("Символ", symbol, 20);
        Field("Размер, пикс.", size, 60);
        Field("Цвет символа", fill, 100);
        Place(outline, 20, 140, 136);
        Place(edge, 160, 140, 120);
        Place(rotate, 20, 180, 160);
        Field("Скорость, об/мин", speed, 220);
        symbol.MaxLength = 32;
        preview.SetBounds(305, 20, 205, 230);
        preview.BackColor = Color.LightSteelBlue;
        preview.SizeMode = PictureBoxSizeMode.CenterImage;
        Controls.Add(preview);
        apply.Text = "Применить";
        Place(apply, 20, 316, 160);
        Button restore = new Button { Text = "Вернуть стрелку" };
        Place(restore, 192, 316, 195);
        status.SetBounds(20, 355, 490, 44);
        Controls.Add(status);
        SetSwatch(fill, Color.Black);
        SetSwatch(edge, Color.White);
        fill.Click += delegate { ChooseColor(fill); };
        edge.Click += delegate { ChooseColor(edge); };
        symbol.TextChanged += delegate { RefreshPreview(); };
        size.ValueChanged += delegate { RefreshPreview(); };
        speed.ValueChanged += delegate { RefreshPreview(); };
        outline.CheckedChanged += delegate { RefreshPreview(); };
        rotate.CheckedChanged += delegate { RefreshPreview(); };
        timer.Tick += delegate {
            int frame = (int)((clock.ElapsedMilliseconds * 60 / (1000L * ticks)) % frames.Length);
            if (preview.Image != frames[frame]) preview.Image = frames[frame];
        };
        apply.Click += delegate {
            try { Pointer.Apply(frames, ticks); active = true; status.Text = "Курсор применён."; }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        restore.Click += delegate { ResetPointer(); };
        FormClosing += delegate(object sender, FormClosingEventArgs e) {
            if (active && !ResetPointer() && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
        };
        FormClosed += delegate { timer.Dispose(); ClearFrames(); if (png != null) png.Dispose(); };
        AcceptButton = apply;
        symbol.Text = "★";
        symbol.SelectAll();
    }

    private void Place(Control control, int x, int y, int width)
    {
        control.SetBounds(x, y, width, 32);
        Controls.Add(control);
    }

    private void Field(string name, Control input, int y)
    {
        Place(new Label { Text = name, TextAlign = ContentAlignment.MiddleLeft }, 20, y, 138);
        input.AccessibleName = name;
        Place(input, 160, y, 120);
    }

    private static void SetSwatch(Button button, Color color)
    {
        button.UseVisualStyleBackColor = false;
        button.BackColor = color;
        button.ForeColor = color.GetBrightness() < 0.5 ? Color.White : Color.Black;
        button.Text = "#" + (color.ToArgb() & 0xFFFFFF).ToString("X6");
    }

    private void ChoosePng()
    {
        using (OpenFileDialog dialog = new OpenFileDialog { Filter = "Изображение PNG (*.png)|*.png", Title = "Выберите PNG для курсора" })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                Bitmap next = Pointer.LoadPng(dialog.FileName);
                if (png != null) png.Dispose();
                png = next;
            }
            catch (Exception ex) { status.Text = "Не удалось открыть PNG. " + ex.Message; return; }
            RefreshPreview();
        }
    }

    private void ChooseColor(Button button)
    {
        using (ColorDialog dialog = new ColorDialog { Color = button.BackColor, FullOpen = true })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            SetSwatch(button, dialog.Color);
            RefreshPreview();
        }
    }

    private void ClearFrames()
    {
        preview.Image = null;
        foreach (Bitmap frame in frames) frame.Dispose();
        frames = new Bitmap[0];
    }

    private void RefreshPreview()
    {
        timer.Stop();
        ClearFrames();
        speed.Enabled = rotate.Checked;
        useSymbol.Enabled = png != null;
        fill.Enabled = outline.Enabled = symbol.Enabled = png == null;
        edge.Enabled = outline.Enabled && outline.Checked;
        try
        {
            // ANI frame durations are measured in sixtieths of a second.
            double period = 3600.0 / (int)speed.Value;
            ticks = Math.Max(1, (int)Math.Ceiling(period / 180));
            int count = rotate.Checked ? (int)Math.Round(period / ticks) : 1;
            frames = png != null ? Pointer.RenderPng(png, (int)size.Value, count) :
                Pointer.Render(symbol.Text, (int)size.Value, fill.BackColor, outline.Checked, edge.BackColor, count);
            preview.Image = frames[0];
            clock.Restart();
            if (count > 1) timer.Start();
            status.Text = "Точка щелчка — в центре символа.";
        }
        catch (ArgumentException ex) { status.Text = ex.Message; }
        apply.Enabled = frames.Length != 0;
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
