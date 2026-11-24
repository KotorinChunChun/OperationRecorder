using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace OpRec
{
    // HWNDと状態だけを読み取る。ウィンドウテキスト、UIA、入力値にはアクセスしない。
    public static class NativeWaitSnapshot
    {
        const int MaxWindows = 256;
        const uint GwOwner = 4, GaParent = 1;

        [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, N.EnumWindowsProc callback, IntPtr data);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint command);

        public static WaitSnapshot Read(IntPtr root, uint pid, bool includeOwnedWindows = false) =>
            ReadScoped(root, pid, includeOwnedWindows, _ => true);

        public static Task<WaitObservation> ObserveAsync(WaitDefinition definition, IntPtr root, uint pid,
            int applicationLimitMs, int callerLimitMs, bool includeOwnedWindows = false, CancellationToken cancellation = default)
        {
            long origin = Environment.TickCount64;
            return ObserveFromAsync(definition, origin, root, pid, applicationLimitMs, callerLimitMs, includeOwnedWindows, cancellation);
        }

        public static async Task<WaitObservation> ObserveFromAsync(WaitDefinition definition, long originTickMs,
            IntPtr root, uint pid, int applicationLimitMs, int callerLimitMs, bool includeOwnedWindows = false,
            CancellationToken cancellation = default)
        {
            using var notifications = new NativeWaitNotifications(root, pid, includeOwnedWindows);
            return await WaitConditionEvaluator.ObserveFromAsync(definition, originTickMs,
                applicationLimitMs, callerLimitMs, _ => Task.FromResult(notifications.Read()),
                notifications.Signal, cancellation).ConfigureAwait(false);
        }

        internal static bool Related(IntPtr root, IntPtr hwnd, bool includeOwned) =>
            hwnd == root || WinUtil.Root(hwnd) == root || includeOwned && GetWindow(hwnd, GwOwner) == root;

        internal static WaitSnapshot ReadScoped(IntPtr root, uint pid, bool includeOwnedWindows, Func<IntPtr, bool> ownedInScope)
        {
            var first = Scan(root, pid, includeOwnedWindows, ownedInScope);
            if (!first.Complete) return first;
            var second = Scan(root, pid, includeOwnedWindows, ownedInScope);
            if (!second.Complete) return second;
            return first.Nodes.SequenceEqual(second.Nodes) ? second : new(false, null, "configuration-changed");
        }

        static WaitSnapshot Scan(IntPtr root, uint pid, bool includeOwned, Func<IntPtr, bool> inScope)
        {
            var nodes = new List<WaitNode>();
            string failure = null;
            bool Add(IntPtr hwnd, WaitRole role)
            {
                if (nodes.Count >= MaxWindows) { failure = "window-limit"; return false; }
                if (!N.IsWindow(hwnd) || WinUtil.PidOf(hwnd) != pid) { failure = "window-read-failed"; return false; }
                var name = WinUtil.ClassOf(hwnd);
                if (string.IsNullOrEmpty(name)) { failure = "window-read-failed"; return false; }
                int? id = role == WaitRole.Control ? N.GetDlgCtrlID(hwnd) : null;
                bool visible = N.IsWindowVisible(hwnd) && !N.IsIconic(hwnd);
                if (role != WaitRole.Control)
                {
                    if (N.DwmGetWindowAttribute(hwnd, N.DWMWA_CLOAKED, out int cloaked, sizeof(int)) != 0)
                    { failure = "window-read-failed"; return false; }
                    visible &= cloaked == 0;
                }
                bool enabled = N.IsWindowEnabled(hwnd);
                var parent = role == WaitRole.Control ? N.GetAncestor(hwnd, GaParent) : IntPtr.Zero;
                if (role == WaitRole.Control)
                {
                    var ancestor = parent;
                    for (int depth = 0; ancestor != root; depth++)
                    {
                        if (depth == 32 || ancestor == IntPtr.Zero || !N.IsWindow(ancestor) || WinUtil.PidOf(ancestor) != pid)
                        { failure = "configuration-changed"; return false; }
                        enabled &= N.IsWindowEnabled(ancestor);
                        ancestor = N.GetAncestor(ancestor, GaParent);
                    }
                    enabled &= N.IsWindowEnabled(root);
                }
                if (!N.IsWindow(hwnd) || WinUtil.PidOf(hwnd) != pid ||
                    (role == WaitRole.Control && WinUtil.Root(hwnd) != root) ||
                    (role == WaitRole.OwnedWindow && GetWindow(hwnd, GwOwner) != root))
                { failure = "configuration-changed"; return false; }
                nodes.Add(new(hwnd.ToInt64(), new(role, name, id is 0 ? null : id), visible, enabled, parent.ToInt64()));
                return true;
            }

            if (root == IntPtr.Zero || pid == 0 || WinUtil.Root(root) != root || !Add(root, WaitRole.Root))
                return new(false, null, failure ?? "root-unavailable");
            EnumChildWindows(root, (child, _) => Add(child, WaitRole.Control), IntPtr.Zero);
            if (failure == null && includeOwned && !N.EnumWindows((hwnd, _) =>
                WinUtil.PidOf(hwnd) != pid || GetWindow(hwnd, GwOwner) != root || !inScope(hwnd) ||
                Add(hwnd, WaitRole.OwnedWindow), IntPtr.Zero))
                failure ??= "enumeration-failed";
            return failure == null ? new(true, nodes.OrderBy(node => node.Instance).ToArray(), OwnedWindowsIncluded: includeOwned)
                : new(false, null, failure);
        }
    }
}
