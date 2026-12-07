// TrackpadEdge - slide a finger along the touchpad edges to change volume / brightness.
//   Bottom edge = volume, top edge = brightness (slide left/right; swap in the tray menu).
// Reads the precision touchpad directly through Raw Input (HID). C# 5 / .NET Framework 4.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace TrackpadEdge
{
    // ------------------------------------------------------------------ native
    static class Native
    {
        public const int WM_INPUT = 0x00FF;
        public const uint RID_INPUT = 0x10000003;
        public const uint RIDI_PREPARSEDDATA = 0x20000005;
        public const uint RIDEV_INPUTSINK = 0x00000100;
        public const uint RIM_TYPEHID = 2;
        public const uint HIDP_STATUS_SUCCESS = 0x00110000;

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTDEVICE
        {
            public ushort usUsagePage;
            public ushort usUsage;
            public uint dwFlags;
            public IntPtr hwndTarget;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTHEADER
        {
            public uint dwType;
            public uint dwSize;
            public IntPtr hDevice;
            public IntPtr wParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HIDP_CAPS
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            public ushort R0, R1, R2, R3, R4, R5, R6, R7, R8, R9, R10, R11, R12, R13, R14, R15, R16;
            public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices;
            public ushort NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices;
            public ushort NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HIDP_VALUE_CAPS
        {
            public ushort UsagePage;
            public byte ReportID;
            public byte IsAlias;
            public ushort BitField;
            public ushort LinkCollection;
            public ushort LinkUsage;
            public ushort LinkUsagePage;
            public byte IsRange, IsStringRange, IsDesignatorRange, IsAbsolute, HasNull, Reserved;
            public ushort BitSize;
            public ushort ReportCount;
            public ushort Res0, Res1, Res2, Res3, Res4;
            public uint UnitsExp;
            public uint Units;
            public int LogicalMin;
            public int LogicalMax;
            public int PhysicalMin;
            public int PhysicalMax;
            // union (NotRange / Range) - 8 ushorts; first is Usage (or UsageMin)
            public ushort Usage;
            public ushort U1, U2, U3, U4, U5, U6, U7;
        }

        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int x, y; }
        [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint dwFlags);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);

        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, IntPtr extra);

        public delegate IntPtr LowLevelKeyboardProc(int code, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int id, LowLevelKeyboardProc proc, IntPtr mod, uint thread);

        [DllImport("user32.dll")]
        public static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        public static extern IntPtr GetModuleHandle(string name);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devs, uint num, uint size);

        [DllImport("user32.dll")]
        public static extern uint GetRawInputData(IntPtr hRawInput, uint cmd, IntPtr data, ref uint size, uint headerSize);

        [DllImport("user32.dll")]
        public static extern uint GetRawInputDeviceInfo(IntPtr hDevice, uint cmd, IntPtr data, ref uint size);

        [DllImport("hid.dll")]
        public static extern uint HidP_GetCaps(IntPtr preparsed, out HIDP_CAPS caps);

        [DllImport("hid.dll")]
        public static extern uint HidP_GetValueCaps(int reportType, IntPtr caps, ref ushort len, IntPtr preparsed);

        [DllImport("hid.dll")]
        public static extern uint HidP_GetUsageValue(int reportType, ushort usagePage, ushort link, ushort usage,
            out uint value, IntPtr preparsed, byte[] report, uint reportLen);

        [DllImport("hid.dll")]
        public static extern uint HidP_GetUsages(int reportType, ushort usagePage, ushort link, ushort[] usageList,
            ref uint usageLen, IntPtr preparsed, byte[] report, uint reportLen);
    }

    // ------------------------------------------------------------------ audio
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(IntPtr notify);
        int UnregisterControlChangeNotify(IntPtr notify);
        int GetChannelCount(out uint count);
        int SetMasterVolumeLevel(float level, ref Guid ctx);
        int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
        int GetMasterVolumeLevel(out float level);
        int GetMasterVolumeLevelScalar(out float level);
        int SetChannelVolumeLevel(uint ch, float level, ref Guid ctx);
        int SetChannelVolumeLevelScalar(uint ch, float level, ref Guid ctx);
        int GetChannelVolumeLevel(uint ch, out float level);
        int GetChannelVolumeLevelScalar(uint ch, out float level);
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    static class Volume
    {
        static IAudioEndpointVolume Open()
        {
            IMMDeviceEnumerator en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            IMMDevice dev;
            en.GetDefaultAudioEndpoint(0 /*render*/, 1 /*multimedia*/, out dev);
            Guid iid = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
            object o;
            dev.Activate(ref iid, 23 /*CLSCTX_ALL*/, IntPtr.Zero, out o);
            Marshal.ReleaseComObject(dev);
            Marshal.ReleaseComObject(en);
            return (IAudioEndpointVolume)o;
        }

        public static float Get()
        {
            try
            {
                IAudioEndpointVolume v = Open();
                float f; v.GetMasterVolumeLevelScalar(out f);
                Marshal.ReleaseComObject(v);
                return f;
            }
            catch { return 0.5f; }
        }

        static volatile float target;
        static readonly AutoResetEvent pending = new AutoResetEvent(false);
        static Thread worker;

        // Changing the volume can take longer than the gap between touchpad reports, so it
        // runs off the UI thread. Values that arrive while it is busy collapse to the newest.
        public static void Set(float level)
        {
            target = level;
            if (worker == null)
            {
                worker = new Thread(delegate() { while (true) { pending.WaitOne(); Apply(target); } });
                worker.IsBackground = true;
                worker.Start();
            }
            pending.Set();
        }

        static void Apply(float level)
        {
            try
            {
                IAudioEndpointVolume v = Open();
                Guid g = Guid.Empty;
                v.SetMasterVolumeLevelScalar(Math.Max(0f, Math.Min(1f, level)), ref g);
                if (level > 0.001f) v.SetMute(false, ref g);
                Marshal.ReleaseComObject(v);
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------ brightness (laptop panel, WMI)
    static class Brightness
    {
        static volatile int target = -1;
        static int applied = -1;
        static Thread worker;
        public static bool Available = true;

        public static float Get()
        {
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("root\\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active=TRUE"))
                {
                    foreach (ManagementObject o in s.Get())
                        return Convert.ToInt32(o["CurrentBrightness"]) / 100f;
                }
            }
            catch { }
            Available = false;
            return 0.5f;
        }

        public static void Set(float level)
        {
            target = (int)Math.Round(Math.Max(0f, Math.Min(1f, level)) * 100f);
            if (worker == null)
            {
                worker = new Thread(Loop);
                worker.IsBackground = true;
                worker.Start();
            }
        }

        static void Loop()
        {
            while (true)
            {
                int t = target;
                if (t >= 0 && t != applied)
                {
                    try
                    {
                        using (ManagementObjectSearcher s = new ManagementObjectSearcher("root\\WMI", "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active=TRUE"))
                        {
                            foreach (ManagementObject o in s.Get())
                                o.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)t });
                        }
                    }
                    catch { }
                    applied = t;
                }
                Thread.Sleep(40);
            }
        }
    }

    // ------------------------------------------------------------------ on-screen display
    // Vertical frosted-glass capsule on the right edge; white fill rises with the level.
    class Osd : Form
    {
        const int W = 38, H = 288, M = 24;           // capsule size and shadow margin (logical px)
        const int EdgeGap = 16;                      // distance from the right screen edge
        const int HoldMs = 1200;

        bool isVolume = true;
        float target, shown;
        int alpha;                                   // 0..255 fade
        bool wantVisible;
        int lastTick;
        readonly float scale;
        Bitmap backdrop;                             // blurred copy of what is behind the capsule
        readonly System.Windows.Forms.Timer anim = new System.Windows.Forms.Timer();

        public Osd()
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(Px(W + 2 * M), Px(H + 2 * M));
            anim.Interval = 15;
            anim.Tick += OnTick;
        }

        int Px(float v) { return (int)Math.Round(v * scale); }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                // LAYERED | TRANSPARENT (click-through) | TOOLWINDOW | NOACTIVATE | TOPMOST
                cp.ExStyle |= 0x00080000 | 0x00000020 | 0x00000080 | 0x08000000 | 0x00000008;
                return cp;
            }
        }

        Point RestPosition()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            return new Point(wa.Right - Px(EdgeGap + W + M), wa.Top + (wa.Height - Height) / 2);
        }

        public void ShowLevel(string text, float v)
        {
            bool vol = text == "Volume";
            v = Math.Max(0f, Math.Min(1f, v));
            if (!wantVisible || vol != isVolume) shown = v;
            isVolume = vol;
            target = v;
            lastTick = Environment.TickCount;
            wantVisible = true;
            if (!Visible)
            {
                alpha = 0;
                CaptureBackdrop();                   // before showing, so we don't capture ourselves
                Show();
            }
            if (!anim.Enabled) anim.Start();
        }

        void CaptureBackdrop()
        {
            if (backdrop != null) { backdrop.Dispose(); backdrop = null; }
            if (baseLayer != null) { baseLayer.Dispose(); baseLayer = null; }
            try
            {
                Point p = RestPosition();
                using (Bitmap raw = new Bitmap(Px(W), Px(H)))
                {
                    using (Graphics g = Graphics.FromImage(raw))
                        g.CopyFromScreen(p.X + Px(M), p.Y + Px(M), 0, 0, raw.Size);
                    backdrop = Blur(raw);
                }
            }
            catch { }
        }

        static Bitmap Scaled(Bitmap src, int w, int h)
        {
            Bitmap dst = new Bitmap(w, h);
            using (Graphics g = Graphics.FromImage(dst))
            using (ImageAttributes ia = new ImageAttributes())
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                ia.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(src, new Rectangle(0, 0, w, h), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, ia);
            }
            return dst;
        }

        static Bitmap Blur(Bitmap src)
        {
            using (Bitmap a = Scaled(src, Math.Max(1, src.Width / 4), Math.Max(1, src.Height / 4)))
            using (Bitmap b = Scaled(a, Math.Max(1, src.Width / 14), Math.Max(1, src.Height / 14)))
            using (Bitmap c = Scaled(b, Math.Max(1, src.Width / 4), Math.Max(1, src.Height / 4)))
                return Scaled(c, src.Width, src.Height);
        }

        void OnTick(object sender, EventArgs e)
        {
            if (wantVisible && Environment.TickCount - lastTick > HoldMs) wantVisible = false;

            if (wantVisible) alpha = Math.Min(255, alpha + 64);
            else alpha = Math.Max(0, alpha - 24);

            shown += (target - shown) * 0.6f;
            if (Math.Abs(target - shown) < 0.002f) shown = target;

            if (alpha == 0 && !wantVisible)
            {
                anim.Stop();
                Hide();
                return;
            }

            float t = 1f - alpha / 255f;
            Point p = RestPosition();
            using (Bitmap bmp = Compose(shown, isVolume, backdrop))
                Apply(bmp, p.X + Px(t * t * 28f), p.Y, alpha);   // slides in from the right
        }

        static GraphicsPath Capsule(RectangleF r)
        {
            float d = r.Width;
            GraphicsPath p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 180);
            p.AddArc(r.X, r.Bottom - d, d, d, 0, 180);
            p.CloseFigure();
            return p;
        }

        Bitmap baseLayer, baseFor;                   // cached shadow + glass, rebuilt per backdrop

        Bitmap BuildBase(Bitmap behind)
        {
            Bitmap bmp = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                g.ScaleTransform(scale, scale);

                RectangleF card = new RectangleF(M, M, W, H);

                // soft shadow
                for (int i = 14; i >= 1; i--)
                {
                    RectangleF s = new RectangleF(card.X - i, card.Y - i + 4, card.Width + 2 * i, card.Height + 2 * i);
                    using (GraphicsPath sp = Capsule(s))
                    using (Brush sb = new SolidBrush(Color.FromArgb(4, 0, 0, 0)))
                        g.FillPath(sb, sp);
                }

                using (GraphicsPath path = Capsule(card))
                {
                    // frosted glass: blurred backdrop + dark tint
                    if (behind != null)
                    {
                        using (TextureBrush tb = new TextureBrush(behind, WrapMode.TileFlipXY))
                        {
                            tb.Transform = new Matrix(1f / scale, 0, 0, 1f / scale, card.X, card.Y);
                            g.FillPath(tb, path);
                        }
                    }
                    using (Brush tint = new SolidBrush(Color.FromArgb(behind != null ? 160 : 235, 24, 24, 28)))
                        g.FillPath(tint, path);
                }
            }
            return bmp;
        }

        public Bitmap Compose(float v, bool volume, Bitmap behind)
        {
            if (baseLayer == null || baseFor != behind)
            {
                if (baseLayer != null) baseLayer.Dispose();
                baseLayer = BuildBase(behind);
                baseFor = behind;
            }

            Bitmap bmp = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.DrawImage(baseLayer, new Rectangle(0, 0, Width, Height), 0, 0, Width, Height, GraphicsUnit.Pixel);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                g.ScaleTransform(scale, scale);

                RectangleF card = new RectangleF(M, M, W, H);
                using (GraphicsPath path = Capsule(card))
                {
                    Color ink = Color.FromArgb(255, 28, 28, 32);
                    DrawContent(g, card, v, volume, Color.White);

                    // level fill, with the icon and number re-drawn dark where covered
                    if (v > 0.001f)
                    {
                        float top = card.Bottom - card.Height * v;
                        GraphicsState st = g.Save();
                        g.SetClip(new RectangleF(card.X - 2, top, card.Width + 4, card.Bottom - top + 2));
                        using (Brush white = new SolidBrush(Color.FromArgb(248, 255, 255, 255)))
                            g.FillPath(white, path);
                        DrawContent(g, card, v, volume, ink);
                        g.Restore(st);
                    }

                    using (Pen border = new Pen(Color.FromArgb(56, 255, 255, 255), 1f))
                        g.DrawPath(border, path);
                }
            }
            return bmp;
        }

        static void DrawContent(Graphics g, RectangleF card, float v, bool volume, Color color)
        {
            // Windows 11 system icons
            string glyph;
            if (!volume) glyph = "";
            else if (v <= 0.001f) glyph = "";
            else if (v < 0.34f) glyph = "";
            else if (v < 0.67f) glyph = "";
            else glyph = "";

            using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
            using (Font icon = new Font("Segoe Fluent Icons", 18f, FontStyle.Regular, GraphicsUnit.Pixel))
            using (Font num = new Font("Segoe UI Semibold", 12f, FontStyle.Regular, GraphicsUnit.Pixel))
            using (Brush b = new SolidBrush(color))
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                g.DrawString(((int)Math.Round(v * 100)).ToString(), num, b, new RectangleF(card.X, card.Y + 10, card.Width, 20), sf);
                g.DrawString(glyph, icon, b, new RectangleF(card.X, card.Bottom - 38, card.Width, 28), sf);
            }
        }

        // Renders a few sample states to a PNG (used by --preview).
        public void SavePreview(string file)
        {
            float[] levels = { 0.0f, 0.3f, 0.65f, 1.0f, 0.55f };
            using (Bitmap sheet = new Bitmap(Width * levels.Length, Height))
            using (Graphics g = Graphics.FromImage(sheet))
            using (LinearGradientBrush bg = new LinearGradientBrush(new Rectangle(0, 0, sheet.Width, sheet.Height),
                Color.FromArgb(60, 110, 190), Color.FromArgb(200, 120, 140), 20f))
            {
                g.FillRectangle(bg, 0, 0, sheet.Width, sheet.Height);
                for (int i = 0; i < levels.Length; i++)
                {
                    using (Bitmap under = sheet.Clone(new Rectangle(i * Width + Px(M), Px(M), Px(W), Px(H)), sheet.PixelFormat))
                    using (Bitmap soft = Blur(under))
                    using (Bitmap card = Compose(levels[i], i < 4, soft))
                        g.DrawImage(card, new Rectangle(i * Width, 0, Width, Height));
                }
                sheet.Save(file, ImageFormat.Png);
            }
        }

        // Pushes the rendered bitmap to the layered window.
        void Apply(Bitmap bmp, int x, int y, int alphaValue)
        {
            IntPtr screenDc = Native.GetDC(IntPtr.Zero);
            IntPtr memDc = Native.CreateCompatibleDC(screenDc);
            IntPtr hBmp = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                hBmp = bmp.GetHbitmap(Color.FromArgb(0));
                old = Native.SelectObject(memDc, hBmp);
                Native.SIZE size = new Native.SIZE(); size.cx = bmp.Width; size.cy = bmp.Height;
                Native.POINT src = new Native.POINT();
                Native.POINT dst = new Native.POINT(); dst.x = x; dst.y = y;
                Native.BLENDFUNCTION bf = new Native.BLENDFUNCTION();
                bf.BlendOp = 0; bf.BlendFlags = 0; bf.SourceConstantAlpha = (byte)alphaValue; bf.AlphaFormat = 1;
                Native.UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref bf, 2);
            }
            finally
            {
                if (old != IntPtr.Zero) Native.SelectObject(memDc, old);
                if (hBmp != IntPtr.Zero) Native.DeleteObject(hBmp);
                Native.DeleteDC(memDc);
                Native.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }
    }

    // ------------------------------------------------------------------ touchpad reader
    class PadInfo
    {
        public IntPtr Preparsed;
        public List<Link> Links = new List<Link>();
        public bool Valid;
    }

    class Link
    {
        public ushort Collection;
        public int XMin, XMax, YMin, YMax;
        public bool HasX, HasY;
    }

    class RawWindow : NativeWindow
    {
        readonly Action<Message> handler;
        public RawWindow(Action<Message> h)
        {
            handler = h;
            CreateParams cp = new CreateParams();
            cp.Caption = "TrackpadEdgeSink";
            cp.Parent = new IntPtr(-3); // HWND_MESSAGE
            CreateHandle(cp);
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_INPUT) handler(m);
            base.WndProc(ref m);
        }
    }

    class EdgeApp : ApplicationContext
    {
        const float EdgeFraction = 0.03f;   // outer 3% of the pad height is an edge zone
        const int TypingGuardMs = 500;      // ignore new touches this soon after a keypress
        const float CornerFraction = 0.03f; // bottom corners: within 3% of the side and the bottom
        const int TapMaxMs = 250;           // a tap is a touch shorter than this
        const int DoubleTapMs = 500;        // max gap between the two taps / clicks
        const float DragStart = 0.02f;      // edge slide starts after moving this far
        const float Gain = 1.4f;            // pad width fraction for a full 0..100% sweep = 1/Gain

        readonly NotifyIcon tray = new NotifyIcon();
        readonly Osd osd = new Osd();
        readonly RawWindow window;
        readonly Dictionary<IntPtr, PadInfo> pads = new Dictionary<IntPtr, PadInfo>();
        readonly bool debug;
        StreamWriter log;

        bool swapped;      // false: bottom=volume, top=brightness
        bool enabled = true;

        // gesture state
        bool touching;
        bool tracking;     // current touch is an edge gesture
        bool edgeIsBottom;
        float startLevel, startX, level;
        static int lastKeyTick = Environment.TickCount - 100000;
        static Native.LowLevelKeyboardProc kbProc = KbHook;
        IntPtr kbHook;

        // corner double tap / click state (corner: -1 bottom-left, 1 bottom-right, 0 neither)
        bool dragging, buttonDown, pressedThisTouch, movedThisTouch;
        int downCorner, downTick, lastCorner, lastClickTick;
        float downX, downY;

        public EdgeApp(bool debugMode)
        {
            debug = debugMode;
            if (debug)
                log = new StreamWriter(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "debug.log"), false) { AutoFlush = true };

            swapped = ReadSetting("Swapped") == "1";
            try
            {
                if (ReadSetting("AutoStartInit") == null) { SetAutoStart(true); WriteSetting("AutoStartInit", "1"); }
                else if (GetAutoStart()) SetAutoStart(true); // refresh path if the exe moved
            }
            catch { }

            window = new RawWindow(OnInput);
            Native.RAWINPUTDEVICE[] rid = new Native.RAWINPUTDEVICE[1];
            rid[0].usUsagePage = 0x0D; // Digitizers
            rid[0].usUsage = 0x05;     // Touch pad
            rid[0].dwFlags = Native.RIDEV_INPUTSINK;
            rid[0].hwndTarget = window.Handle;
            if (!Native.RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf(typeof(Native.RAWINPUTDEVICE))))
                MessageBox.Show("Could not register for touchpad input.", "TrackpadEdge");

            kbHook = Native.SetWindowsHookEx(13, kbProc, Native.GetModuleHandle(null), 0);
            BuildTray();
            Log("started, swapped=" + swapped);
        }

        static IntPtr KbHook(int code, IntPtr w, IntPtr l)
        {
            if (code >= 0) lastKeyTick = Environment.TickCount;
            return Native.CallNextHookEx(IntPtr.Zero, code, w, l);
        }

        // ---------------------------------------------------------- tray
        void BuildTray()
        {
            Bitmap bmp = new Bitmap(32, 32);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (Brush b = new SolidBrush(Color.FromArgb(0, 150, 255))) g.FillRectangle(b, 4, 6, 24, 20);
                using (Brush b = new SolidBrush(Color.White)) { g.FillRectangle(b, 6, 8, 4, 16); g.FillRectangle(b, 22, 8, 4, 16); }
            }
            tray.Icon = Icon.FromHandle(bmp.GetHicon());
            tray.Text = "TrackpadEdge";

            ContextMenuStrip menu = new ContextMenuStrip();
            ToolStripMenuItem en = new ToolStripMenuItem("Enabled") { Checked = true, CheckOnClick = true };
            en.CheckedChanged += delegate { enabled = en.Checked; if (!enabled) { touching = false; tracking = false; } };
            ToolStripMenuItem sw = new ToolStripMenuItem("Swap edges (bottom = brightness)") { Checked = swapped, CheckOnClick = true };
            sw.CheckedChanged += delegate { swapped = sw.Checked; WriteSetting("Swapped", swapped ? "1" : "0"); };
            ToolStripMenuItem auto = new ToolStripMenuItem("Start with Windows") { Checked = GetAutoStart(), CheckOnClick = true };
            auto.CheckedChanged += delegate { SetAutoStart(auto.Checked); };
            ToolStripMenuItem quit = new ToolStripMenuItem("Quit");
            quit.Click += delegate { tray.Visible = false; Application.Exit(); };
            menu.Items.AddRange(new ToolStripItem[] { en, sw, auto, new ToolStripSeparator(), quit });
            tray.ContextMenuStrip = menu;
            tray.Visible = true;
        }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        static bool GetAutoStart()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) { return k != null && k.GetValue("TrackpadEdge") != null; }
        }
        static void SetAutoStart(bool on)
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                if (on) k.SetValue("TrackpadEdge", "\"" + Application.ExecutablePath + "\"");
                else k.DeleteValue("TrackpadEdge", false);
            }
        }
        static string ReadSetting(string name)
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\TrackpadEdge")) { return k == null ? null : k.GetValue(name) as string; }
        }
        static void WriteSetting(string name, string v)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\TrackpadEdge")) { k.SetValue(name, v); }
        }

        void Log(string s) { if (log != null) log.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff") + " " + s); }

        // ---------------------------------------------------------- raw input
        PadInfo GetPad(IntPtr hDevice)
        {
            PadInfo p;
            if (pads.TryGetValue(hDevice, out p)) return p;
            p = new PadInfo();
            pads[hDevice] = p;

            uint size = 0;
            Native.GetRawInputDeviceInfo(hDevice, Native.RIDI_PREPARSEDDATA, IntPtr.Zero, ref size);
            if (size == 0) return p;
            IntPtr pre = Marshal.AllocHGlobal((int)size);
            if (Native.GetRawInputDeviceInfo(hDevice, Native.RIDI_PREPARSEDDATA, pre, ref size) == 0xFFFFFFFF) return p;
            p.Preparsed = pre;

            Native.HIDP_CAPS caps;
            if (Native.HidP_GetCaps(pre, out caps) != Native.HIDP_STATUS_SUCCESS) return p;
            ushort n = caps.NumberInputValueCaps;
            int sz = Marshal.SizeOf(typeof(Native.HIDP_VALUE_CAPS));
            IntPtr buf = Marshal.AllocHGlobal(sz * Math.Max(1, (int)n));
            if (Native.HidP_GetValueCaps(0, buf, ref n, pre) == Native.HIDP_STATUS_SUCCESS)
            {
                Dictionary<ushort, Link> map = new Dictionary<ushort, Link>();
                for (int i = 0; i < n; i++)
                {
                    Native.HIDP_VALUE_CAPS vc = (Native.HIDP_VALUE_CAPS)Marshal.PtrToStructure(
                        new IntPtr(buf.ToInt64() + (long)i * sz), typeof(Native.HIDP_VALUE_CAPS));
                    if (vc.UsagePage != 0x01 || vc.IsRange != 0) continue;
                    if (vc.Usage != 0x30 && vc.Usage != 0x31) continue;
                    Link l;
                    if (!map.TryGetValue(vc.LinkCollection, out l)) { l = new Link(); l.Collection = vc.LinkCollection; map[vc.LinkCollection] = l; }
                    if (vc.Usage == 0x30) { l.XMin = vc.LogicalMin; l.XMax = vc.LogicalMax; l.HasX = true; }
                    else { l.YMin = vc.LogicalMin; l.YMax = vc.LogicalMax; l.HasY = true; }
                }
                foreach (Link l in map.Values) if (l.HasX && l.HasY && l.XMax > l.XMin && l.YMax > l.YMin) p.Links.Add(l);
                p.Valid = p.Links.Count > 0;
            }
            Marshal.FreeHGlobal(buf);
            Log("pad " + hDevice + " valid=" + p.Valid + " contacts=" + p.Links.Count +
                (p.Valid ? " X[" + p.Links[0].XMin + ".." + p.Links[0].XMax + "] Y[" + p.Links[0].YMin + ".." + p.Links[0].YMax + "]" : ""));
            return p;
        }

        void OnInput(Message m)
        {
            if (!enabled) return;
            uint size = 0;
            uint hs = (uint)Marshal.SizeOf(typeof(Native.RAWINPUTHEADER));
            Native.GetRawInputData(m.LParam, Native.RID_INPUT, IntPtr.Zero, ref size, hs);
            if (size == 0) return;
            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (Native.GetRawInputData(m.LParam, Native.RID_INPUT, buf, ref size, hs) != size) return;
                Native.RAWINPUTHEADER hdr = (Native.RAWINPUTHEADER)Marshal.PtrToStructure(buf, typeof(Native.RAWINPUTHEADER));
                if (hdr.dwType != Native.RIM_TYPEHID) return;

                int off = (int)hs;
                uint sizeHid = (uint)Marshal.ReadInt32(buf, off);
                uint count = (uint)Marshal.ReadInt32(buf, off + 4);
                PadInfo pad = GetPad(hdr.hDevice);
                if (!pad.Valid || sizeHid == 0) return;

                for (uint i = 0; i < count; i++)
                {
                    byte[] report = new byte[sizeHid];
                    Marshal.Copy(new IntPtr(buf.ToInt64() + off + 8 + (long)i * sizeHid), report, 0, (int)sizeHid);
                    ProcessReport(pad, report);
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        void ProcessReport(PadInfo pad, byte[] report)
        {
            bool seen = false;
            int tips = 0;
            Link first = null; float fx = 0, fy = 0;

            foreach (Link l in pad.Links)
            {
                uint xv, yv;
                if (Native.HidP_GetUsageValue(0, 0x01, l.Collection, 0x30, out xv, pad.Preparsed, report, (uint)report.Length) != Native.HIDP_STATUS_SUCCESS) continue;
                if (Native.HidP_GetUsageValue(0, 0x01, l.Collection, 0x31, out yv, pad.Preparsed, report, (uint)report.Length) != Native.HIDP_STATUS_SUCCESS) continue;
                seen = true;

                ushort[] usages = new ushort[16];
                uint ulen = (uint)usages.Length;
                bool tip = false;
                if (Native.HidP_GetUsages(0, 0x0D, l.Collection, usages, ref ulen, pad.Preparsed, report, (uint)report.Length) == Native.HIDP_STATUS_SUCCESS)
                    for (int k = 0; k < ulen; k++) if (usages[k] == 0x42) tip = true;

                if (tip)
                {
                    tips++;
                    if (first == null)
                    {
                        first = l;
                        fx = (float)(xv - l.XMin) / (l.XMax - l.XMin);
                        fy = (float)(yv - l.YMin) / (l.YMax - l.YMin);
                    }
                }
            }
            if (!seen) return;

            // total finger count reported by the pad (hybrid mode splits fingers across reports)
            uint cc;
            int fingers = tips;
            if (Native.HidP_GetUsageValue(0, 0x0D, 0, 0x54, out cc, pad.Preparsed, report, (uint)report.Length) == Native.HIDP_STATUS_SUCCESS)
                fingers = Math.Max(tips, (int)cc);

            if (debug && first != null) Log("tip x=" + fx.ToString("0.00") + " y=" + fy.ToString("0.00") + " fingers=" + fingers);

            bool button = IsButtonDown(pad, report);
            bool newPress = button && !buttonDown;
            buttonDown = button;

            if (tips == 0)
            {
                if (touching && !pressedThisTouch && !movedThisTouch && Environment.TickCount - downTick <= TapMaxMs)
                    RegisterClick(downCorner);
                touching = false; tracking = false;
                return;
            }

            if (!touching)
            {
                touching = true;
                tracking = false;
                dragging = false;
                pressedThisTouch = false;
                movedThisTouch = fingers != 1;
                downTick = Environment.TickCount;
                downX = fx; downY = fy;
                downCorner = 0;
                if (fingers == 1 && Environment.TickCount - lastKeyTick > TypingGuardMs && fy > 1f - CornerFraction)
                    downCorner = fx > 1f - CornerFraction ? 1 : (fx < CornerFraction ? -1 : 0);
                if (newPress) { pressedThisTouch = true; RegisterClick(downCorner); }
                if (fingers == 1 && Environment.TickCount - lastKeyTick > TypingGuardMs)
                {
                    bool bottom = fy > 1f - EdgeFraction;
                    bool top = fy < EdgeFraction;
                    if (bottom || top)
                    {
                        tracking = true;
                        edgeIsBottom = bottom;
                        startX = fx;
                        startLevel = IsVolume() ? Volume.Get() : Brightness.Get();
                        level = startLevel;
                        Log("gesture start " + (IsVolume() ? "volume" : "brightness") + " from " + startLevel.ToString("0.00"));
                    }
                }
                return;
            }

            if (fingers > 1 || Math.Abs(fx - downX) > DragStart || Math.Abs(fy - downY) > 0.05f) movedThisTouch = true;
            if (newPress)
            {
                pressedThisTouch = true;
                RegisterClick(movedThisTouch ? 0 : downCorner);
            }

            if (!tracking) return;
            if (fingers > 1 || Environment.TickCount - lastKeyTick < 150) { tracking = false; return; } // second finger = a normal gesture, back off

            if (!dragging)
            {
                if (Math.Abs(fx - startX) < DragStart) return; // a resting finger or tap changes nothing
                dragging = true;
                startX = fx;
            }

            level = Math.Max(0f, Math.Min(1f, startLevel + (fx - startX) * Gain)); // finger right = more
            if (IsVolume()) { Volume.Set(level); osd.ShowLevel("Volume", level); }
            else { Brightness.Set(level); osd.ShowLevel("Brightness", level); }
        }

        static bool IsButtonDown(PadInfo pad, byte[] report)
        {
            ushort[] usages = new ushort[16];
            uint len = (uint)usages.Length;
            if (Native.HidP_GetUsages(0, 0x09, 0, usages, ref len, pad.Preparsed, report, (uint)report.Length) != Native.HIDP_STATUS_SUCCESS) return false;
            for (int k = 0; k < len; k++) if (usages[k] == 1) return true;
            return false;
        }

        // Two taps or clicks in the same bottom corner: right = next track, left = previous track.
        void RegisterClick(int corner)
        {
            int now = Environment.TickCount;
            if (corner != 0 && corner == lastCorner && now - lastClickTick <= DoubleTapMs)
            {
                byte vk = corner > 0 ? (byte)0xB0 : (byte)0xB1;      // VK_MEDIA_NEXT_TRACK / PREV_TRACK
                Native.keybd_event(vk, 0, 1, IntPtr.Zero);
                Native.keybd_event(vk, 0, 3, IntPtr.Zero);
                Log(corner > 0 ? "next track" : "previous track");
                lastCorner = 0;
                return;
            }
            lastCorner = corner;
            lastClickTick = now;
            if (corner != 0) Log("corner tap " + corner);
        }

        bool IsVolume() { return swapped ? !edgeIsBottom : edgeIsBottom; }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Native.SetProcessDPIAware();
            if (args.Length == 2 && args[0] == "--preview")
            {
                using (Osd o = new Osd()) o.SavePreview(args[1]);
                return;
            }
            bool created;
            using (Mutex mx = new Mutex(true, "TrackpadEdge.SingleInstance", out created))
            {
                if (!created) return;
                Application.EnableVisualStyles();
                bool debug = Array.IndexOf(args, "--debug") >= 0;
                Application.Run(new EdgeApp(debug));
            }
        }
    }
}
