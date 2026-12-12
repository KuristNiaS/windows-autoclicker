using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace DesktopAutoClicker
{
    internal sealed class HotkeyWindow : NativeWindow, IDisposable
    {
        private const int ToggleId = 1;
        private const int StopId = 2;
        private const int PauseId = 3;
        private const uint NoRepeat = 0x4000;
        private const uint CtrlAlt = 0x0003;
        private const uint CtrlShift = 0x0006;
        private const uint F6 = 0x75;
        private const uint F7 = 0x76;
        private readonly Action toggle;
        private readonly Action stop;
        private readonly Action pause;
        private readonly uint toggleModifiers;
        private readonly uint stopModifiers;

        internal string ToggleKey { get; private set; }
        internal string StopKey { get; private set; }
        internal string PauseKey { get; private set; }

        internal HotkeyWindow(Action toggle, Action stop, Action pause)
        {
            this.toggle = toggle;
            this.stop = stop;
            this.pause = pause;
            CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); // HWND_MESSAGE
            ToggleKey = Register(ToggleId, F6, "F6", out toggleModifiers);
            StopKey = Register(StopId, F7, "F7", out stopModifiers);
            if (NativeInput.RegisterHotKey(Handle, PauseId, NoRepeat | CtrlShift, F6))
                PauseKey = "Ctrl+Shift+F6";
        }

        private string Register(int id, uint key, string name, out uint modifiers)
        {
            modifiers = 0;
            if (NativeInput.RegisterHotKey(Handle, id, NoRepeat, key))
                return name;
            if (NativeInput.RegisterHotKey(Handle, id, NoRepeat | CtrlAlt, key))
            {
                modifiers = CtrlAlt;
                return "Ctrl+Alt+" + name;
            }
            return null;
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0312)
            {
                int id = message.WParam.ToInt32();
                long keyData = message.LParam.ToInt64();
                long key = (keyData >> 16) & 0xffff;
                long modifiers = keyData & 0x000f;
                if (id == ToggleId && ToggleKey != null && key == F6 && modifiers == toggleModifiers)
                    toggle();
                else if (id == StopId && StopKey != null && key == F7 && modifiers == stopModifiers)
                    stop();
                else if (id == PauseId && PauseKey != null && key == F6 && modifiers == CtrlShift)
                    pause();
                return;
            }
            base.WndProc(ref message);
        }

        public void Dispose()
        {
            if (Handle == IntPtr.Zero)
                return;
            if (ToggleKey != null)
                NativeInput.UnregisterHotKey(Handle, ToggleId);
            if (StopKey != null)
                NativeInput.UnregisterHotKey(Handle, StopId);
            if (PauseKey != null)
                NativeInput.UnregisterHotKey(Handle, PauseId);
            DestroyHandle();
        }
    }

    internal sealed class BackgroundTarget
    {
        private readonly IntPtr handle;
        private readonly uint process;
        private readonly uint thread;
        private IntPtr receiver;
        private uint receiverProcess;
        private uint receiverThread;
        private IntPtr receiverPosition;

        internal string Title { get; private set; }

        internal BackgroundTarget(IntPtr handle, string title)
        {
            this.handle = handle;
            Title = title;
            thread = GetWindowThreadProcessId(handle, out process);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ClientRect
        {
            internal int Left;
            internal int Top;
            internal int Right;
            internal int Bottom;
        }

        private delegate bool WindowCallback(IntPtr handle, IntPtr data);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumWindows(WindowCallback callback, IntPtr data);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr window, StringBuilder text, int size);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsIconic(IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsChild(IntPtr parent, IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetClientRect(IntPtr window, out ClientRect rect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ClientToScreen(IntPtr window, ref Point point);

        [DllImport("user32.dll")]
        private static extern int MapWindowPoints(IntPtr from, IntPtr to, ref Point point, uint count);

        [DllImport("user32.dll")]
        private static extern IntPtr ChildWindowFromPointEx(IntPtr window, Point point, uint flags);

        [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessage(IntPtr window, uint message, IntPtr state, IntPtr position);

        internal static List<BackgroundTarget> ListWindows()
        {
            var result = new List<BackgroundTarget>();
            using (Process current = Process.GetCurrentProcess())
            {
                EnumWindows(delegate(IntPtr window, IntPtr data)
                {
                    uint owner;
                    GetWindowThreadProcessId(window, out owner);
                    if (owner == current.Id || !IsWindowVisible(window))
                        return true;

                    var title = new StringBuilder(512);
                    if (GetWindowText(window, title, title.Capacity) > 0)
                        result.Add(new BackgroundTarget(window, title.ToString()));
                    return true;
                }, IntPtr.Zero);
            }
            return result;
        }

        public override string ToString()
        {
            return Title;
        }

        private static bool IsSameWindow(IntPtr window, uint originalProcess, uint originalThread)
        {
            if (originalThread == 0)
                return false;
            uint owner;
            return GetWindowThreadProcessId(window, out owner) == originalThread && owner == originalProcess;
        }

        internal bool TryGetBounds(out Rectangle screenBounds)
        {
            screenBounds = Rectangle.Empty;
            ClientRect rect;
            Point origin = Point.Empty;
            if (!IsSameWindow(handle, process, thread) || !IsWindowVisible(handle) || IsIconic(handle) ||
                !GetClientRect(handle, out rect) || !ClientToScreen(handle, ref origin) || rect.Right <= 0 || rect.Bottom <= 0)
                return false;

            screenBounds = new Rectangle(origin, new Size(rect.Right, rect.Bottom));
            return true;
        }

        internal void Prepare(Point clientPoint)
        {
            Rectangle bounds;
            if (!TryGetBounds(out bounds))
                throw new InvalidOperationException("目标窗口已关闭、隐藏或最小化。");
            if (!new Rectangle(Point.Empty, bounds.Size).Contains(clientPoint))
                throw new InvalidOperationException("点位已超出目标窗口的内容区域。");

            const uint skipUnavailableChildren = 0x0007;
            IntPtr window = handle;
            while (true)
            {
                IntPtr child = ChildWindowFromPointEx(window, clientPoint, skipUnavailableChildren);
                if (child == window || child == IntPtr.Zero)
                    break;
                MapWindowPoints(window, child, ref clientPoint, 1);
                window = child;
            }

            if (clientPoint.X < short.MinValue || clientPoint.X > short.MaxValue ||
                clientPoint.Y < short.MinValue || clientPoint.Y > short.MaxValue)
                throw new InvalidOperationException("点位超出 Windows 鼠标消息的坐标范围。");

            receiver = window;
            receiverThread = GetWindowThreadProcessId(window, out receiverProcess);
            receiverPosition = new IntPtr((int)((uint)(ushort)clientPoint.X | ((uint)(ushort)clientPoint.Y << 16)));
        }

        internal void Send(ClickButton button, bool down)
        {
            bool valid = IsSameWindow(handle, process, thread) && IsSameWindow(receiver, receiverProcess, receiverThread) &&
                (receiver == handle || IsChild(handle, receiver));
            if (!valid)
            {
                if (down)
                    throw new InvalidOperationException("目标窗口或点击控件已关闭。");
                return;
            }

            bool right = button == ClickButton.Right;
            uint message = right ? 0x0204u : 0x0201u; // WM_RBUTTONDOWN or WM_LBUTTONDOWN
            int state = down ? (right ? 2 : 1) : 0;
            if (!PostMessage(receiver, down ? message : message + 1, new IntPtr(state), receiverPosition))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "目标窗口无法接收后台鼠标消息。");
        }
    }
}
