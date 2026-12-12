using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using SFML.Window;

namespace KeyOverlay
{
    public readonly record struct RawInputTransition(
        InputBinding Binding,
        bool IsDown,
        long TimestampTicks);

    public sealed class InputMonitor : IDisposable
    {
        private sealed class TrackedSnapshot
        {
            public readonly InputBinding[] Bindings;
            public readonly bool[] States;
            public readonly long[] LastRawEventTicks;

            public TrackedSnapshot(InputBinding[] bindings)
            {
                Bindings = bindings;
                States = new bool[bindings.Length];
                LastRawEventTicks = new long[bindings.Length];
            }
        }

        private readonly ConcurrentQueue<RawInputTransition> _events = new();
        private volatile TrackedSnapshot _snapshot = new(Array.Empty<InputBinding>());
        private readonly bool _startMonitorThread;
        private Thread _workerThread;
        private volatile bool _stopRequested;
        private IntPtr _win32Hwnd;
        private uint _win32ThreadId;

        public bool RequiresMainThreadFallback { get; private set; }

        public InputMonitor(bool startMonitorThread = true)
        {
            _startMonitorThread = startMonitorThread;
            if (startMonitorThread)
            {
                StartWorker();
            }
        }

        public void SetTrackedBindings(IReadOnlyList<InputBinding> bindings)
        {
            var unique = bindings != null
                ? bindings.Distinct().ToArray()
                : Array.Empty<InputBinding>();
            _snapshot = new TrackedSnapshot(unique);
        }

        public bool TryDequeue(out RawInputTransition transition)
            => _events.TryDequeue(out transition);

        public void EnqueueSimulated(InputBinding binding, bool isDown, long timestampTicks)
        {
            _events.Enqueue(new RawInputTransition(binding, isDown, timestampTicks));
        }

        public void PollMainThreadFallback()
        {
            var snap = _snapshot;
            if (snap.Bindings.Length == 0)
                return;

            long now = HighResClock.NowTicks;
            for (int i = 0; i < snap.Bindings.Length; i++)
            {
                var binding = snap.Bindings[i];
                bool down = binding.Kind switch
                {
                    InputKind.KeyboardKey => Keyboard.IsKeyPressed(binding.KeyboardKey),
                    InputKind.MouseButton => Mouse.IsButtonPressed(binding.MouseButton),
                    _ => false
                };

                if (down != snap.States[i])
                {
                    snap.States[i] = down;
                    _events.Enqueue(new RawInputTransition(binding, down, now));
                }
            }
        }

        private void StartWorker()
        {
            if (OperatingSystem.IsWindows())
            {
                _workerThread = new Thread(RunWindowsLoop)
                {
                    IsBackground = true,
                    Name = "KeyOverlay-WinInput",
                    Priority = ThreadPriority.Highest
                };
                _workerThread.Start();
            }
            else if (OperatingSystem.IsLinux())
            {
                _workerThread = new Thread(RunLinuxLoop)
                {
                    IsBackground = true,
                    Name = "KeyOverlay-LinuxInput",
                    Priority = ThreadPriority.Highest
                };
                _workerThread.Start();
            }
            else if (OperatingSystem.IsMacOS())
            {
                _workerThread = new Thread(RunMacLoop)
                {
                    IsBackground = true,
                    Name = "KeyOverlay-MacInput",
                    Priority = ThreadPriority.Highest
                };
                _workerThread.Start();
            }
            else
            {
                RequiresMainThreadFallback = true;
            }
        }

        public void Dispose()
        {
            _stopRequested = true;
            if (OperatingSystem.IsWindows())
            {
                IntPtr hwnd = _win32Hwnd;
                if (hwnd != IntPtr.Zero)
                    PostMessageW(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                uint tid = _win32ThreadId;
                if (tid != 0)
                    PostThreadMessageW(tid, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            }

            if (_workerThread != null && _workerThread.IsAlive)
            {
                _workerThread.Join(500);
            }
        }

        #region Windows RawInput + Safety Reconciliation

        private const uint WM_DESTROY = 0x0002;
        private const uint WM_CLOSE = 0x0010;
        private const uint WM_QUIT = 0x0012;
        private const uint WM_INPUT = 0x00FF;
        private const uint PM_REMOVE = 0x0001;
        private const uint QS_ALLINPUT = 0x04FF;
        private const uint RID_INPUT = 0x10000003;
        private const int RIM_TYPEMOUSE = 0;
        private const int RIM_TYPEKEYBOARD = 1;
        private const uint RIDEV_INPUTSINK = 0x00000100;
        private const ushort RI_KEY_BREAK = 0x0001;
        private const ushort RI_KEY_E0 = 0x0002;
        private const int SM_SWAPBUTTON = 23;
        private static readonly IntPtr HWND_MESSAGE = new(-3);

        private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        private WndProcDelegate _wndProcKeepAlive;
        private IntPtr _win32RawNativeBuf;
        private int _win32RawBufCapacity;
        private byte[] _win32RawManagedBuf;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEXW
        {
            public uint cbSize;
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICE
        {
            public ushort usUsagePage;
            public ushort usUsage;
            public uint dwFlags;
            public IntPtr hwndTarget;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTHEADER
        {
            public int dwType;
            public int dwSize;
            public IntPtr hDevice;
            public IntPtr wParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public POINT pt;
        }

        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint period);

        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint period);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandleW(string lpModuleName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowExW(
            uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
            int x, int y, int nWidth, int nHeight,
            IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern void PostQuitMessage(int nExitCode);

        [DllImport("user32.dll")]
        private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool PostThreadMessageW(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterRawInputDevices(
            [In] RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

        [DllImport("user32.dll")]
        private static extern uint GetRawInputData(
            IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

        [DllImport("user32.dll")]
        private static extern uint MsgWaitForMultipleObjects(
            uint nCount, IntPtr pHandles, bool fWaitAll, uint dwMilliseconds, uint dwWakeMask);

        [DllImport("user32.dll")]
        private static extern bool PeekMessageW(
            out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessageW(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        private void RunWindowsLoop()
        {
            bool timerActive = false;
            try
            {
                if (timeBeginPeriod(1) == 0)
                    timerActive = true;
            }
            catch
            {
                // Non-fatal if winmm is unavailable.
            }

            _win32ThreadId = GetCurrentThreadId();
            string className = $"KeyOverlayRawInput_{Guid.NewGuid():N}";
            IntPtr hInstance = GetModuleHandleW(null);
            _wndProcKeepAlive = Win32WndProc;

            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcKeepAlive),
                hInstance = hInstance,
                lpszClassName = className
            };

            ushort atom = RegisterClassExW(ref wc);
            IntPtr hwnd = atom != 0
                ? CreateWindowExW(0, className, string.Empty, 0, 0, 0, 0, 0, HWND_MESSAGE, IntPtr.Zero, hInstance, IntPtr.Zero)
                : IntPtr.Zero;

            bool rawRegistered = false;
            if (hwnd != IntPtr.Zero)
            {
                _win32Hwnd = hwnd;
                var devices = new[]
                {
                    new RAWINPUTDEVICE
                    {
                        usUsagePage = 0x01,
                        usUsage = 0x06, // Keyboard
                        dwFlags = RIDEV_INPUTSINK,
                        hwndTarget = hwnd
                    },
                    new RAWINPUTDEVICE
                    {
                        usUsagePage = 0x01,
                        usUsage = 0x02, // Mouse
                        dwFlags = RIDEV_INPUTSINK,
                        hwndTarget = hwnd
                    }
                };
                rawRegistered = RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
            }

            try
            {
                if (!rawRegistered)
                {
                    RunWindowsPollingFallback();
                    return;
                }

                long reconcileGraceTicks = HighResClock.MillisecondsToTicks(12.0);
                while (!_stopRequested)
                {
                    MsgWaitForMultipleObjects(0, IntPtr.Zero, false, 2, QS_ALLINPUT);

                    while (PeekMessageW(out MSG msg, IntPtr.Zero, 0, 0, PM_REMOVE))
                    {
                        if (msg.message == WM_QUIT)
                        {
                            _stopRequested = true;
                            break;
                        }
                        TranslateMessage(ref msg);
                        DispatchMessageW(ref msg);
                    }

                    if (_stopRequested)
                        break;

                    ReconcileWindowsReleasedKeys(reconcileGraceTicks);
                }
            }
            finally
            {
                _win32Hwnd = IntPtr.Zero;
                if (hwnd != IntPtr.Zero)
                    DestroyWindow(hwnd);
                if (atom != 0)
                    UnregisterClassW(className, hInstance);
                if (_win32RawNativeBuf != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(_win32RawNativeBuf);
                    _win32RawNativeBuf = IntPtr.Zero;
                    _win32RawBufCapacity = 0;
                }
                if (timerActive)
                {
                    try { timeEndPeriod(1); } catch { }
                }
            }
        }

        private void RunWindowsPollingFallback()
        {
            while (!_stopRequested)
            {
                long now = HighResClock.NowTicks;
                var snap = _snapshot;
                bool swapMouse = GetSystemMetrics(SM_SWAPBUTTON) != 0;

                for (int i = 0; i < snap.Bindings.Length; i++)
                {
                    bool down = IsWin32BindingAsyncDown(snap.Bindings[i], swapMouse);
                    if (down != snap.States[i])
                    {
                        snap.States[i] = down;
                        _events.Enqueue(new RawInputTransition(snap.Bindings[i], down, now));
                    }
                }

                Thread.Sleep(1);
            }
        }

        private void ReconcileWindowsReleasedKeys(long graceTicks)
        {
            var snap = _snapshot;
            if (snap.Bindings.Length == 0)
                return;

            long now = HighResClock.NowTicks;
            bool swapMouse = GetSystemMetrics(SM_SWAPBUTTON) != 0;

            for (int i = 0; i < snap.Bindings.Length; i++)
            {
                if (!snap.States[i])
                    continue;
                if (now - snap.LastRawEventTicks[i] < graceTicks)
                    continue;

                if (!IsWin32BindingAsyncDown(snap.Bindings[i], swapMouse))
                {
                    snap.States[i] = false;
                    snap.LastRawEventTicks[i] = now;
                    _events.Enqueue(new RawInputTransition(snap.Bindings[i], false, now));
                }
            }
        }

        private static bool IsWin32BindingAsyncDown(InputBinding binding, bool swapMouse)
        {
            int vk = binding.Kind switch
            {
                InputKind.CapsLock => 0x14,
                InputKind.KeyboardKey => ToWin32VirtualKey(binding.KeyboardKey),
                InputKind.MouseButton => binding.MouseButton switch
                {
                    Mouse.Button.Left => swapMouse ? 0x02 : 0x01,
                    Mouse.Button.Right => swapMouse ? 0x01 : 0x02,
                    Mouse.Button.Middle => 0x04,
                    Mouse.Button.XButton1 => 0x05,
                    Mouse.Button.XButton2 => 0x06,
                    _ => 0
                },
                _ => 0
            };

            return vk != 0 && (GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        private IntPtr Win32WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WM_INPUT)
            {
                long timestamp = HighResClock.NowTicks;
                uint headerSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
                uint size = 0;
                GetRawInputData(lParam, RID_INPUT, IntPtr.Zero, ref size, headerSize);
                if (size > 0 && size <= 4096)
                {
                    if ((int)size > _win32RawBufCapacity)
                    {
                        if (_win32RawNativeBuf != IntPtr.Zero)
                            Marshal.FreeHGlobal(_win32RawNativeBuf);
                        int newCap = Math.Max(256, (int)size);
                        _win32RawNativeBuf = Marshal.AllocHGlobal(newCap);
                        _win32RawManagedBuf = new byte[newCap];
                        _win32RawBufCapacity = newCap;
                    }

                    if (GetRawInputData(lParam, RID_INPUT, _win32RawNativeBuf, ref size, headerSize) == size)
                    {
                        Marshal.Copy(_win32RawNativeBuf, _win32RawManagedBuf, 0, (int)size);
                        ProcessWin32RawInput(new ReadOnlySpan<byte>(_win32RawManagedBuf, 0, (int)size), (int)headerSize, timestamp);
                    }
                }
                return DefWindowProcW(hwnd, msg, wParam, lParam);
            }

            if (msg == WM_CLOSE)
            {
                DestroyWindow(hwnd);
                return IntPtr.Zero;
            }

            if (msg == WM_DESTROY)
            {
                PostQuitMessage(0);
                return IntPtr.Zero;
            }

            return DefWindowProcW(hwnd, msg, wParam, lParam);
        }

        private void ProcessWin32RawInput(ReadOnlySpan<byte> data, int headerSize, long timestamp)
        {
            if (data.Length < headerSize + 8)
                return;

            int dwType = BitConverter.ToInt32(data);
            var snap = _snapshot;
            if (snap.Bindings.Length == 0)
                return;

            if (dwType == RIM_TYPEKEYBOARD)
            {
                if (data.Length < headerSize + 8)
                    return;

                ushort makeCode = BitConverter.ToUInt16(data.Slice(headerSize + 0, 2));
                ushort flags = BitConverter.ToUInt16(data.Slice(headerSize + 2, 2));
                ushort vKey = BitConverter.ToUInt16(data.Slice(headerSize + 6, 2));

                if (vKey == 0 || vKey == 0xFF)
                    return;

                bool isE0 = (flags & RI_KEY_E0) != 0;
                if (vKey == 0x10) // VK_SHIFT
                {
                    uint mapped = MapVirtualKeyW(makeCode, 3);
                    vKey = mapped != 0 ? (ushort)mapped : (isE0 ? (ushort)0xA1 : (ushort)0xA0);
                }
                else if (vKey == 0x11) // VK_CONTROL
                {
                    vKey = isE0 ? (ushort)0xA3 : (ushort)0xA2;
                }
                else if (vKey == 0x12) // VK_MENU
                {
                    vKey = isE0 ? (ushort)0xA5 : (ushort)0xA4;
                }

                bool isDown = (flags & RI_KEY_BREAK) == 0;
                for (int i = 0; i < snap.Bindings.Length; i++)
                {
                    var b = snap.Bindings[i];
                    int targetVk = b.Kind == InputKind.CapsLock
                        ? 0x14
                        : b.Kind == InputKind.KeyboardKey ? ToWin32VirtualKey(b.KeyboardKey) : 0;
                    if (targetVk == vKey && snap.States[i] != isDown)
                    {
                        snap.States[i] = isDown;
                        snap.LastRawEventTicks[i] = timestamp;
                        _events.Enqueue(new RawInputTransition(b, isDown, timestamp));
                    }
                }
            }
            else if (dwType == RIM_TYPEMOUSE)
            {
                if (data.Length < headerSize + 6)
                    return;

                // RAWMOUSE layout: usFlags (2) + alignment padding (2) -> ulButtons/usButtonFlags at +4
                ushort buttonFlags = BitConverter.ToUInt16(data.Slice(headerSize + 4, 2));
                if (buttonFlags == 0)
                    return;

                HandleMouseButtonFlags(snap, buttonFlags, Mouse.Button.Left, 0x0001, 0x0002, timestamp);
                HandleMouseButtonFlags(snap, buttonFlags, Mouse.Button.Right, 0x0004, 0x0008, timestamp);
                HandleMouseButtonFlags(snap, buttonFlags, Mouse.Button.Middle, 0x0010, 0x0020, timestamp);
                HandleMouseButtonFlags(snap, buttonFlags, Mouse.Button.XButton1, 0x0040, 0x0080, timestamp);
                HandleMouseButtonFlags(snap, buttonFlags, Mouse.Button.XButton2, 0x0100, 0x0200, timestamp);
            }
        }

        private void HandleMouseButtonFlags(
            TrackedSnapshot snap,
            ushort buttonFlags,
            Mouse.Button button,
            ushort downMask,
            ushort upMask,
            long timestamp)
        {
            bool downFlag = (buttonFlags & downMask) != 0;
            bool upFlag = (buttonFlags & upMask) != 0;
            if (!downFlag && !upFlag)
                return;

            for (int i = 0; i < snap.Bindings.Length; i++)
            {
                var b = snap.Bindings[i];
                if (b.Kind != InputKind.MouseButton || b.MouseButton != button)
                    continue;

                if (downFlag && !snap.States[i])
                {
                    snap.States[i] = true;
                    snap.LastRawEventTicks[i] = timestamp;
                    _events.Enqueue(new RawInputTransition(b, true, timestamp));
                }
                if (upFlag && snap.States[i])
                {
                    snap.States[i] = false;
                    snap.LastRawEventTicks[i] = timestamp;
                    _events.Enqueue(new RawInputTransition(b, false, timestamp));
                }
            }
        }

        private static int ToWin32VirtualKey(Keyboard.Key key) => key switch
        {
            Keyboard.Key.A => 'A',
            Keyboard.Key.B => 'B',
            Keyboard.Key.C => 'C',
            Keyboard.Key.D => 'D',
            Keyboard.Key.E => 'E',
            Keyboard.Key.F => 'F',
            Keyboard.Key.G => 'G',
            Keyboard.Key.H => 'H',
            Keyboard.Key.I => 'I',
            Keyboard.Key.J => 'J',
            Keyboard.Key.K => 'K',
            Keyboard.Key.L => 'L',
            Keyboard.Key.M => 'M',
            Keyboard.Key.N => 'N',
            Keyboard.Key.O => 'O',
            Keyboard.Key.P => 'P',
            Keyboard.Key.Q => 'Q',
            Keyboard.Key.R => 'R',
            Keyboard.Key.S => 'S',
            Keyboard.Key.T => 'T',
            Keyboard.Key.U => 'U',
            Keyboard.Key.V => 'V',
            Keyboard.Key.W => 'W',
            Keyboard.Key.X => 'X',
            Keyboard.Key.Y => 'Y',
            Keyboard.Key.Z => 'Z',
            Keyboard.Key.Num0 => '0',
            Keyboard.Key.Num1 => '1',
            Keyboard.Key.Num2 => '2',
            Keyboard.Key.Num3 => '3',
            Keyboard.Key.Num4 => '4',
            Keyboard.Key.Num5 => '5',
            Keyboard.Key.Num6 => '6',
            Keyboard.Key.Num7 => '7',
            Keyboard.Key.Num8 => '8',
            Keyboard.Key.Num9 => '9',
            Keyboard.Key.Escape => 0x1B,
            Keyboard.Key.LControl => 0xA2,
            Keyboard.Key.LShift => 0xA0,
            Keyboard.Key.LAlt => 0xA4,
            Keyboard.Key.LSystem => 0x5B,
            Keyboard.Key.RControl => 0xA3,
            Keyboard.Key.RShift => 0xA1,
            Keyboard.Key.RAlt => 0xA5,
            Keyboard.Key.RSystem => 0x5C,
            Keyboard.Key.Menu => 0x5D,
            Keyboard.Key.LBracket => 0xDB,
            Keyboard.Key.RBracket => 0xDD,
            Keyboard.Key.Semicolon => 0xBA,
            Keyboard.Key.Comma => 0xBC,
            Keyboard.Key.Period => 0xBE,
            Keyboard.Key.Quote => 0xDE,
            Keyboard.Key.Slash => 0xBF,
            Keyboard.Key.Backslash => 0xDC,
            Keyboard.Key.Tilde => 0xC0,
            Keyboard.Key.Equal => 0xBB,
            Keyboard.Key.Hyphen => 0xBD,
            Keyboard.Key.Space => 0x20,
            Keyboard.Key.Enter => 0x0D,
            Keyboard.Key.Backspace => 0x08,
            Keyboard.Key.Tab => 0x09,
            Keyboard.Key.PageUp => 0x21,
            Keyboard.Key.PageDown => 0x22,
            Keyboard.Key.End => 0x23,
            Keyboard.Key.Home => 0x24,
            Keyboard.Key.Insert => 0x2D,
            Keyboard.Key.Delete => 0x2E,
            Keyboard.Key.Add => 0x6B,
            Keyboard.Key.Subtract => 0x6D,
            Keyboard.Key.Multiply => 0x6A,
            Keyboard.Key.Divide => 0x6F,
            Keyboard.Key.Left => 0x25,
            Keyboard.Key.Right => 0x27,
            Keyboard.Key.Up => 0x26,
            Keyboard.Key.Down => 0x28,
            Keyboard.Key.Numpad0 => 0x60,
            Keyboard.Key.Numpad1 => 0x61,
            Keyboard.Key.Numpad2 => 0x62,
            Keyboard.Key.Numpad3 => 0x63,
            Keyboard.Key.Numpad4 => 0x64,
            Keyboard.Key.Numpad5 => 0x65,
            Keyboard.Key.Numpad6 => 0x66,
            Keyboard.Key.Numpad7 => 0x67,
            Keyboard.Key.Numpad8 => 0x68,
            Keyboard.Key.Numpad9 => 0x69,
            Keyboard.Key.F1 => 0x70,
            Keyboard.Key.F2 => 0x71,
            Keyboard.Key.F3 => 0x72,
            Keyboard.Key.F4 => 0x73,
            Keyboard.Key.F5 => 0x74,
            Keyboard.Key.F6 => 0x75,
            Keyboard.Key.F7 => 0x76,
            Keyboard.Key.F8 => 0x77,
            Keyboard.Key.F9 => 0x78,
            Keyboard.Key.F10 => 0x79,
            Keyboard.Key.F11 => 0x7A,
            Keyboard.Key.F12 => 0x7B,
            Keyboard.Key.F13 => 0x7C,
            Keyboard.Key.F14 => 0x7D,
            Keyboard.Key.F15 => 0x7E,
            Keyboard.Key.Pause => 0x13,
            _ => 0
        };

        #endregion

        #region Linux Private-Display X11 High-Res Polling

        [StructLayout(LayoutKind.Sequential)]
        private struct Timespec
        {
            public long tv_sec;
            public long tv_nsec;
        }

        [DllImport("libc", EntryPoint = "nanosleep")]
        private static extern int LinuxNanoSleep(ref Timespec req, IntPtr rem);

        [DllImport("libX11.so.6")]
        private static extern IntPtr XOpenDisplay(IntPtr displayName);

        [DllImport("libX11.so.6")]
        private static extern int XCloseDisplay(IntPtr display);

        [DllImport("libX11.so.6")]
        private static extern IntPtr XDefaultRootWindow(IntPtr display);

        [DllImport("libX11.so.6")]
        private static extern byte XKeysymToKeycode(IntPtr display, ulong keysym);

        [DllImport("libX11.so.6")]
        private static extern int XQueryKeymap(IntPtr display, byte[] keysReturn);

        [DllImport("libX11.so.6")]
        private static extern int XQueryPointer(
            IntPtr display,
            IntPtr w,
            out IntPtr rootReturn,
            out IntPtr childReturn,
            out int rootX,
            out int rootY,
            out int winX,
            out int winY,
            out uint maskReturn);

        private void RunLinuxLoop()
        {
            IntPtr display = IntPtr.Zero;
            try
            {
                display = XOpenDisplay(IntPtr.Zero);
            }
            catch
            {
                display = IntPtr.Zero;
            }

            if (display == IntPtr.Zero)
            {
                RequiresMainThreadFallback = true;
                return;
            }

            try
            {
                IntPtr rootWindow = XDefaultRootWindow(display);
                byte[] keymap = new byte[32];
                TrackedSnapshot lastSnap = null;
                byte[] keycodes = Array.Empty<byte>();
                bool hasMouseBindings = false;
                var sleepReq = new Timespec { tv_sec = 0, tv_nsec = 450_000 };

                while (!_stopRequested)
                {
                    var snap = _snapshot;
                    if (!ReferenceEquals(snap, lastSnap))
                    {
                        lastSnap = snap;
                        keycodes = new byte[snap.Bindings.Length];
                        hasMouseBindings = false;
                        for (int i = 0; i < snap.Bindings.Length; i++)
                        {
                            var b = snap.Bindings[i];
                            if (b.Kind == InputKind.CapsLock)
                            {
                                keycodes[i] = XKeysymToKeycode(display, 0xFFE5); // XK_Caps_Lock
                            }
                            else if (b.Kind == InputKind.KeyboardKey)
                            {
                                (ulong primary, ulong fallback) = ToX11KeySyms(b.KeyboardKey);
                                byte code = primary != 0 ? XKeysymToKeycode(display, primary) : (byte)0;
                                if (code == 0 && fallback != 0)
                                    code = XKeysymToKeycode(display, fallback);
                                keycodes[i] = code;
                            }
                            else if (b.Kind == InputKind.MouseButton)
                            {
                                hasMouseBindings = true;
                            }
                        }
                    }

                    if (snap.Bindings.Length > 0)
                    {
                        XQueryKeymap(display, keymap);
                        uint mouseMask = 0;
                        if (hasMouseBindings)
                        {
                            XQueryPointer(display, rootWindow, out _, out _, out _, out _, out _, out _, out mouseMask);
                        }

                        long now = HighResClock.NowTicks;
                        for (int i = 0; i < snap.Bindings.Length; i++)
                        {
                            var b = snap.Bindings[i];
                            bool down = false;
                            if (b.Kind == InputKind.MouseButton)
                            {
                                down = b.MouseButton switch
                                {
                                    Mouse.Button.Left => (mouseMask & (1u << 8)) != 0,
                                    Mouse.Button.Middle => (mouseMask & (1u << 9)) != 0,
                                    Mouse.Button.Right => (mouseMask & (1u << 10)) != 0,
                                    _ => false
                                };
                            }
                            else
                            {
                                byte code = keycodes[i];
                                if (code != 0)
                                    down = (keymap[code >> 3] & (1 << (code & 7))) != 0;
                            }

                            if (down != snap.States[i])
                            {
                                snap.States[i] = down;
                                _events.Enqueue(new RawInputTransition(b, down, now));
                            }
                        }
                    }

                    LinuxNanoSleep(ref sleepReq, IntPtr.Zero);
                }
            }
            catch
            {
                RequiresMainThreadFallback = true;
            }
            finally
            {
                if (display != IntPtr.Zero)
                {
                    try { XCloseDisplay(display); } catch { }
                }
            }
        }

        private static (ulong primary, ulong fallback) ToX11KeySyms(Keyboard.Key key) => key switch
        {
            Keyboard.Key.A => (0x0061, 0),
            Keyboard.Key.B => (0x0062, 0),
            Keyboard.Key.C => (0x0063, 0),
            Keyboard.Key.D => (0x0064, 0),
            Keyboard.Key.E => (0x0065, 0),
            Keyboard.Key.F => (0x0066, 0),
            Keyboard.Key.G => (0x0067, 0),
            Keyboard.Key.H => (0x0068, 0),
            Keyboard.Key.I => (0x0069, 0),
            Keyboard.Key.J => (0x006A, 0),
            Keyboard.Key.K => (0x006B, 0),
            Keyboard.Key.L => (0x006C, 0),
            Keyboard.Key.M => (0x006D, 0),
            Keyboard.Key.N => (0x006E, 0),
            Keyboard.Key.O => (0x006F, 0),
            Keyboard.Key.P => (0x0070, 0),
            Keyboard.Key.Q => (0x0071, 0),
            Keyboard.Key.R => (0x0072, 0),
            Keyboard.Key.S => (0x0073, 0),
            Keyboard.Key.T => (0x0074, 0),
            Keyboard.Key.U => (0x0075, 0),
            Keyboard.Key.V => (0x0076, 0),
            Keyboard.Key.W => (0x0077, 0),
            Keyboard.Key.X => (0x0078, 0),
            Keyboard.Key.Y => (0x0079, 0),
            Keyboard.Key.Z => (0x007A, 0),
            Keyboard.Key.Num0 => (0x0030, 0),
            Keyboard.Key.Num1 => (0x0031, 0),
            Keyboard.Key.Num2 => (0x0032, 0),
            Keyboard.Key.Num3 => (0x0033, 0),
            Keyboard.Key.Num4 => (0x0034, 0),
            Keyboard.Key.Num5 => (0x0035, 0),
            Keyboard.Key.Num6 => (0x0036, 0),
            Keyboard.Key.Num7 => (0x0037, 0),
            Keyboard.Key.Num8 => (0x0038, 0),
            Keyboard.Key.Num9 => (0x0039, 0),
            Keyboard.Key.Escape => (0xFF1B, 0),
            Keyboard.Key.LControl => (0xFFE3, 0),
            Keyboard.Key.LShift => (0xFFE1, 0),
            Keyboard.Key.LAlt => (0xFFE9, 0),
            Keyboard.Key.LSystem => (0xFFEB, 0),
            Keyboard.Key.RControl => (0xFFE4, 0),
            Keyboard.Key.RShift => (0xFFE2, 0),
            Keyboard.Key.RAlt => (0xFFEA, 0),
            Keyboard.Key.RSystem => (0xFFEC, 0),
            Keyboard.Key.Menu => (0xFF67, 0),
            Keyboard.Key.LBracket => (0x005B, 0),
            Keyboard.Key.RBracket => (0x005D, 0),
            Keyboard.Key.Semicolon => (0x003B, 0),
            Keyboard.Key.Comma => (0x002C, 0),
            Keyboard.Key.Period => (0x002E, 0),
            Keyboard.Key.Quote => (0x0027, 0),
            Keyboard.Key.Slash => (0x002F, 0),
            Keyboard.Key.Backslash => (0x005C, 0),
            Keyboard.Key.Tilde => (0x0060, 0),
            Keyboard.Key.Equal => (0x003D, 0),
            Keyboard.Key.Hyphen => (0x002D, 0),
            Keyboard.Key.Space => (0x0020, 0),
            Keyboard.Key.Enter => (0xFF0D, 0),
            Keyboard.Key.Backspace => (0xFF08, 0),
            Keyboard.Key.Tab => (0xFF09, 0),
            Keyboard.Key.PageUp => (0xFF55, 0),
            Keyboard.Key.PageDown => (0xFF56, 0),
            Keyboard.Key.End => (0xFF57, 0),
            Keyboard.Key.Home => (0xFF50, 0),
            Keyboard.Key.Insert => (0xFF63, 0),
            Keyboard.Key.Delete => (0xFFFF, 0),
            Keyboard.Key.Add => (0xFFAB, 0),
            Keyboard.Key.Subtract => (0xFFAD, 0),
            Keyboard.Key.Multiply => (0xFFAA, 0),
            Keyboard.Key.Divide => (0xFFAF, 0),
            Keyboard.Key.Left => (0xFF51, 0),
            Keyboard.Key.Right => (0xFF53, 0),
            Keyboard.Key.Up => (0xFF52, 0),
            Keyboard.Key.Down => (0xFF54, 0),
            Keyboard.Key.Numpad0 => (0xFF9E, 0xFFB0),
            Keyboard.Key.Numpad1 => (0xFF9C, 0xFFB1),
            Keyboard.Key.Numpad2 => (0xFF99, 0xFFB2),
            Keyboard.Key.Numpad3 => (0xFF9B, 0xFFB3),
            Keyboard.Key.Numpad4 => (0xFF96, 0xFFB4),
            Keyboard.Key.Numpad5 => (0xFF9D, 0xFFB5),
            Keyboard.Key.Numpad6 => (0xFF98, 0xFFB6),
            Keyboard.Key.Numpad7 => (0xFF95, 0xFFB7),
            Keyboard.Key.Numpad8 => (0xFF97, 0xFFB8),
            Keyboard.Key.Numpad9 => (0xFF9A, 0xFFB9),
            Keyboard.Key.F1 => (0xFFBE, 0),
            Keyboard.Key.F2 => (0xFFBF, 0),
            Keyboard.Key.F3 => (0xFFC0, 0),
            Keyboard.Key.F4 => (0xFFC1, 0),
            Keyboard.Key.F5 => (0xFFC2, 0),
            Keyboard.Key.F6 => (0xFFC3, 0),
            Keyboard.Key.F7 => (0xFFC4, 0),
            Keyboard.Key.F8 => (0xFFC5, 0),
            Keyboard.Key.F9 => (0xFFC6, 0),
            Keyboard.Key.F10 => (0xFFC7, 0),
            Keyboard.Key.F11 => (0xFFC8, 0),
            Keyboard.Key.F12 => (0xFFC9, 0),
            Keyboard.Key.F13 => (0xFFCA, 0),
            Keyboard.Key.F14 => (0xFFCB, 0),
            Keyboard.Key.F15 => (0xFFCC, 0),
            Keyboard.Key.Pause => (0xFF13, 0),
            _ => (0, 0)
        };

        #endregion

        #region macOS CoreGraphics High-Res Polling

        private const string CoreGraphicsFramework = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";

        [DllImport(CoreGraphicsFramework)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool CGEventSourceKeyState(int stateID, ushort key);

        [DllImport(CoreGraphicsFramework)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool CGEventSourceButtonState(int stateID, uint button);

        [DllImport("libSystem.B.dylib", EntryPoint = "nanosleep")]
        private static extern int MacNanoSleep(ref Timespec req, IntPtr rem);

        private void RunMacLoop()
        {
            try
            {
                var sleepReq = new Timespec { tv_sec = 0, tv_nsec = 450_000 };
                bool? lastCapsLatched = null;

                while (!_stopRequested)
                {
                    var snap = _snapshot;
                    long now = HighResClock.NowTicks;

                    for (int i = 0; i < snap.Bindings.Length; i++)
                    {
                        var b = snap.Bindings[i];
                        if (b.Kind == InputKind.CapsLock)
                        {
                            // On macOS kVK_CapsLock (0x39) latches with toggle state; emit a press+release pulse on flip.
                            bool latched = CGEventSourceKeyState(1, 0x39);
                            if (lastCapsLatched.HasValue && latched != lastCapsLatched.Value)
                            {
                                _events.Enqueue(new RawInputTransition(b, true, now));
                                _events.Enqueue(new RawInputTransition(b, false, now));
                            }
                            lastCapsLatched = latched;
                            continue;
                        }

                        bool down = false;
                        if (b.Kind == InputKind.KeyboardKey)
                        {
                            int macCode = ToMacKeyCode(b.KeyboardKey);
                            if (macCode >= 0)
                                down = CGEventSourceKeyState(1, (ushort)macCode);
                        }
                        else if (b.Kind == InputKind.MouseButton)
                        {
                            uint btn = b.MouseButton switch
                            {
                                Mouse.Button.Left => 0,
                                Mouse.Button.Right => 1,
                                Mouse.Button.Middle => 2,
                                Mouse.Button.XButton1 => 3,
                                Mouse.Button.XButton2 => 4,
                                _ => uint.MaxValue
                            };
                            if (btn != uint.MaxValue)
                                down = CGEventSourceButtonState(1, btn);
                        }

                        if (down != snap.States[i])
                        {
                            snap.States[i] = down;
                            _events.Enqueue(new RawInputTransition(b, down, now));
                        }
                    }

                    MacNanoSleep(ref sleepReq, IntPtr.Zero);
                }
            }
            catch
            {
                RequiresMainThreadFallback = true;
            }
        }

        private static int ToMacKeyCode(Keyboard.Key key) => key switch
        {
            Keyboard.Key.A => 0x00,
            Keyboard.Key.S => 0x01,
            Keyboard.Key.D => 0x02,
            Keyboard.Key.F => 0x03,
            Keyboard.Key.H => 0x04,
            Keyboard.Key.G => 0x05,
            Keyboard.Key.Z => 0x06,
            Keyboard.Key.X => 0x07,
            Keyboard.Key.C => 0x08,
            Keyboard.Key.V => 0x09,
            Keyboard.Key.B => 0x0B,
            Keyboard.Key.Q => 0x0C,
            Keyboard.Key.W => 0x0D,
            Keyboard.Key.E => 0x0E,
            Keyboard.Key.R => 0x0F,
            Keyboard.Key.Y => 0x10,
            Keyboard.Key.T => 0x11,
            Keyboard.Key.Num1 => 0x12,
            Keyboard.Key.Num2 => 0x13,
            Keyboard.Key.Num3 => 0x14,
            Keyboard.Key.Num4 => 0x15,
            Keyboard.Key.Num6 => 0x16,
            Keyboard.Key.Num5 => 0x17,
            Keyboard.Key.Equal => 0x18,
            Keyboard.Key.Num9 => 0x19,
            Keyboard.Key.Num7 => 0x1A,
            Keyboard.Key.Hyphen => 0x1B,
            Keyboard.Key.Num8 => 0x1C,
            Keyboard.Key.Num0 => 0x1D,
            Keyboard.Key.RBracket => 0x1E,
            Keyboard.Key.O => 0x1F,
            Keyboard.Key.U => 0x20,
            Keyboard.Key.LBracket => 0x21,
            Keyboard.Key.I => 0x22,
            Keyboard.Key.P => 0x23,
            Keyboard.Key.Enter => 0x24,
            Keyboard.Key.L => 0x25,
            Keyboard.Key.J => 0x26,
            Keyboard.Key.Quote => 0x27,
            Keyboard.Key.K => 0x28,
            Keyboard.Key.Semicolon => 0x29,
            Keyboard.Key.Backslash => 0x2A,
            Keyboard.Key.Comma => 0x2B,
            Keyboard.Key.Slash => 0x2C,
            Keyboard.Key.N => 0x2D,
            Keyboard.Key.M => 0x2E,
            Keyboard.Key.Period => 0x2F,
            Keyboard.Key.Tab => 0x30,
            Keyboard.Key.Space => 0x31,
            Keyboard.Key.Tilde => 0x32,
            Keyboard.Key.Backspace => 0x33,
            Keyboard.Key.Escape => 0x35,
            Keyboard.Key.RSystem => 0x36,
            Keyboard.Key.LSystem => 0x37,
            Keyboard.Key.LShift => 0x38,
            Keyboard.Key.LAlt => 0x3A,
            Keyboard.Key.LControl => 0x3B,
            Keyboard.Key.RShift => 0x3C,
            Keyboard.Key.RAlt => 0x3D,
            Keyboard.Key.RControl => 0x3E,
            Keyboard.Key.F1 => 0x7A,
            Keyboard.Key.F2 => 0x78,
            Keyboard.Key.F3 => 0x63,
            Keyboard.Key.F4 => 0x76,
            Keyboard.Key.F5 => 0x60,
            Keyboard.Key.F6 => 0x61,
            Keyboard.Key.F7 => 0x62,
            Keyboard.Key.F8 => 0x64,
            Keyboard.Key.F9 => 0x65,
            Keyboard.Key.F10 => 0x6D,
            Keyboard.Key.F11 => 0x67,
            Keyboard.Key.F12 => 0x6F,
            Keyboard.Key.F13 => 0x69,
            Keyboard.Key.F14 => 0x6B,
            Keyboard.Key.F15 => 0x71,
            Keyboard.Key.Insert => 0x72,
            Keyboard.Key.Home => 0x73,
            Keyboard.Key.PageUp => 0x74,
            Keyboard.Key.Delete => 0x75,
            Keyboard.Key.End => 0x77,
            Keyboard.Key.PageDown => 0x79,
            Keyboard.Key.Left => 0x7B,
            Keyboard.Key.Right => 0x7C,
            Keyboard.Key.Down => 0x7D,
            Keyboard.Key.Up => 0x7E,
            Keyboard.Key.Numpad0 => 0x52,
            Keyboard.Key.Numpad1 => 0x53,
            Keyboard.Key.Numpad2 => 0x54,
            Keyboard.Key.Numpad3 => 0x55,
            Keyboard.Key.Numpad4 => 0x56,
            Keyboard.Key.Numpad5 => 0x57,
            Keyboard.Key.Numpad6 => 0x58,
            Keyboard.Key.Numpad7 => 0x59,
            Keyboard.Key.Numpad9 => 0x5B,
            Keyboard.Key.Numpad8 => 0x5C,
            Keyboard.Key.Add => 0x45,
            Keyboard.Key.Subtract => 0x4E,
            Keyboard.Key.Multiply => 0x43,
            Keyboard.Key.Divide => 0x4B,
            _ => -1
        };

        #endregion
    }
}
