using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Windows.Forms;

namespace DesktopAutoClicker
{
    [DataContract]
    public enum ClickButton
    {
        [EnumMember] Left,
        [EnumMember] Right
    }

    [DataContract]
    public sealed class ClickPoint
    {
        [DataMember(IsRequired = true)] public int X { get; set; }
        [DataMember(IsRequired = true)] public int Y { get; set; }
        [DataMember(IsRequired = true)] public ClickButton Button { get; set; }
        [DataMember(IsRequired = true)] public int HoldMs { get; set; }
        [DataMember(IsRequired = true)] public int IntervalMs { get; set; }
    }

    [DataContract]
    public sealed class ClickProfile
    {
        [DataMember(IsRequired = true)] public int Version { get; set; }
        [DataMember(IsRequired = true)] public bool Repeat { get; set; }
        [DataMember(IsRequired = true)] public List<ClickPoint> Points { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool WindowRelative { get; set; }

        private static readonly DataContractJsonSerializer Serializer =
            new DataContractJsonSerializer(typeof(ClickProfile));

        public static ClickProfile Load(string path)
        {
            ClickProfile profile;
            using (FileStream file = File.OpenRead(path))
                profile = (ClickProfile)Serializer.ReadObject(file);

            if (profile == null || (profile.Version != 1 && profile.Version != 2) || profile.Points == null)
                throw new InvalidDataException("配置格式或版本无法读取。");

            foreach (ClickPoint point in profile.Points)
            {
                if (point == null || point.HoldMs < 0 || point.IntervalMs < 0 ||
                    !Enum.IsDefined(typeof(ClickButton), point.Button))
                    throw new InvalidDataException("配置中的点位、按键或时间设置无效。");
            }

            return profile;
        }

        public void Save(string path)
        {
            path = Path.GetFullPath(path);
            string temp = Path.Combine(Path.GetDirectoryName(path), Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (FileStream file = new FileStream(temp, FileMode.CreateNew))
                    Serializer.WriteObject(file, this);

                if (File.Exists(path))
                    File.Replace(temp, path, null);
                else
                    File.Move(temp, path);
            }
            finally
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
        }
    }

    internal static class NativeInput
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MouseInput
        {
            public int X;
            public int Y;
            public uint Data;
            public uint Flags;
            public uint Time;
            public UIntPtr ExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Input
        {
            public uint Type;
            public MouseInput Mouse;
        }

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool UnregisterHotKey(IntPtr window, int id);

        [DllImport("user32.dll")]
        internal static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int key);

        internal static bool EscapeIsDown()
        {
            return GetAsyncKeyState(0x1B) < 0;
        }

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint count, ref Input input, int inputSize);

        internal static void Move(Point location)
        {
            if (!SetCursorPos(location.X, location.Y))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法移动鼠标到指定点位。");
        }

        internal static void Send(ClickButton button, bool down)
        {
            uint flags = button == ClickButton.Right ? 0x0008u : 0x0002u;
            if (!down)
                flags <<= 1;

            Input input = new Input { Mouse = new MouseInput { Flags = flags } };
            if (SendInput(1, ref input, Marshal.SizeOf(typeof(Input))) != 1)
                throw new Win32Exception(Marshal.GetLastWin32Error(), down ? "无法按下鼠标按键。" : "无法松开鼠标按键。");
        }
    }

    internal sealed class Playback : IDisposable
    {
        private readonly Timer timer = new Timer();
        private readonly Action<Point> move;
        private readonly Action<ClickButton, bool> send;
        private IList<ClickPoint> points;
        private int next;
        private bool repeat;
        private ClickButton? held;

        internal bool Started { get { return points != null; } }
        internal bool Running { get; private set; }
        internal event Action Completed;
        internal event Action<Exception> Failed;

        internal Playback(Action<Point> move, Action<ClickButton, bool> send)
        {
            this.move = move;
            this.send = send;
            timer.Tick += Tick;
        }

        internal void Start(IList<ClickPoint> settings, bool loop)
        {
            Stop();
            points = settings;
            repeat = loop;
            next = 0;
            Resume();
        }

        internal void Resume()
        {
            Release();
            Running = true;
            Schedule(250);
        }

        internal void Pause()
        {
            Running = false;
            timer.Stop();
            Release();
        }

        internal void Stop()
        {
            Pause();
            points = null;
        }

        private void Schedule(int delay)
        {
            timer.Interval = Math.Max(1, delay);
            timer.Start();
        }

        private void Release()
        {
            if (!held.HasValue)
                return;

            send(held.Value, false);
            held = null;
        }

        private void Tick(object sender, EventArgs args)
        {
            timer.Stop();
            if (!Running)
                return;

            try
            {
                ClickPoint point = points[next];
                if (!held.HasValue)
                {
                    move(new Point(point.X, point.Y));
                    send(point.Button, true);
                    held = point.Button;
                    if (point.HoldMs > 0)
                    {
                        Schedule(point.HoldMs);
                        return;
                    }
                }

                Release();
                next++;
                if (next == points.Count)
                {
                    if (!repeat)
                    {
                        Stop();
                        if (Completed != null)
                            Completed();
                        return;
                    }
                    next = 0;
                }
                Schedule(point.IntervalMs);
            }
            catch (Exception error)
            {
                try { Stop(); }
                catch (Exception releaseError) { error = releaseError; }
                if (Failed != null)
                    Failed(error);
            }
        }

        public void Dispose()
        {
            try { Stop(); }
            finally { timer.Dispose(); }
        }
    }
}
