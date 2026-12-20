using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace OpRec
{
    // 通知は再確認のきっかけ。判定には毎回構成全体を読み直す。
    internal sealed class NativeWaitNotifications : IDisposable
    {
        readonly uint pid;
        readonly IntPtr root;
        readonly bool includeOwned;
        readonly Thread worker;
        volatile uint threadId;
        volatile bool stopping, rootDestroyed;
        long revision;
        internal SemaphoreSlim Signal { get; } = new(0, 1);

        [DllImport("user32.dll")] static extern bool PeekMessage(out N.MSG message, IntPtr hwnd, uint min, uint max, uint remove);

        internal NativeWaitNotifications(IntPtr root, uint pid, bool includeOwned)
        {
            this.root = root;
            this.pid = pid;
            this.includeOwned = includeOwned;
            if (root == IntPtr.Zero || pid == 0) return;
            worker = new Thread(Run) { IsBackground = true, Name = "OperationRecorder wait notifications" };
            worker.Start();
        }

        internal WaitSnapshot Read()
        {
            if (rootDestroyed) return new(false, null, "root-destroyed");
            long before = Interlocked.Read(ref revision);
            var snapshot = NativeWaitSnapshot.Read(root, pid, includeOwned);
            return before == Interlocked.Read(ref revision) ? snapshot : new(false, null, "configuration-changed");
        }

        void Run()
        {
            PeekMessage(out _, IntPtr.Zero, 0, 0, 0);
            threadId = N.GetCurrentThreadId();
            if (stopping) return;
            N.WinEventProc callback = OnEvent;
            var hook = N.SetWinEventHook(0x8000, N.EVENT_OBJECT_STATECHANGE, IntPtr.Zero, callback, pid, 0, N.WINEVENT_OUTOFCONTEXT);
            if (hook == IntPtr.Zero) return;
            try { while (!stopping && N.GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { } }
            finally { N.UnhookWinEvent(hook); GC.KeepAlive(callback); }
        }

        void OnEvent(IntPtr hook, uint evt, IntPtr hwnd, int obj, int child, uint thread, uint time)
        {
            if (stopping || hwnd == IntPtr.Zero || child != N.CHILDID_SELF ||
                obj is not (N.OBJID_WINDOW or N.OBJID_CLIENT) || evt is not (0x8000 or N.EVENT_OBJECT_DESTROY or
                    N.EVENT_OBJECT_SHOW or N.EVENT_OBJECT_HIDE or N.EVENT_OBJECT_STATECHANGE)) return;
            // 破棄通知ではすでに親子関係を読めない。PIDを限定したフックで構成を再確認する。
            if (evt != N.EVENT_OBJECT_DESTROY && !NativeWaitSnapshot.Related(root, hwnd, includeOwned)) return;
            if (evt == N.EVENT_OBJECT_DESTROY && hwnd == root && obj == N.OBJID_WINDOW) rootDestroyed = true;
            Interlocked.Increment(ref revision);
            if (Signal.CurrentCount == 0) Signal.Release();
        }

        public void Dispose()
        {
            stopping = true;
            uint id = threadId;
            if (id != 0 && worker.IsAlive) N.PostThreadMessage(id, N.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        }
    }
}
