using System.Runtime.InteropServices;

namespace HsrLoreOverlay.App;

/// <summary>
/// 手前のウィンドウが崩壊：スターレイルのものか（設定の「崩壊：スターレイルの画面のときだけ反応する」）。
/// ホットキーが押されたときに1回だけ見る。待機中のフックやタイマーは使わない。
/// ゲームのプロセスは開かない（OpenProcess を使わない）: プロセスの一覧のスナップショット（タスクマネージャーと同じ情報）から、
/// 手前のウィンドウのプロセスの番号に当たる実行ファイルの名前を引く。ゲームのメモリ・ファイルには触れない。
/// </summary>
internal static class GameWindow
{
    /// <summary>ゲームのプロセスの名前（拡張子なし。大文字・小文字は区別しない）。</summary>
    public const string ProcessName = "StarRail";

    /// <summary>
    /// 手前のウィンドウがゲームか。分からないとき（手前のウィンドウがない、一覧を取れない）は、ゲームではないと決めつけず true を返す。
    /// </summary>
    public static bool IsForegroundGame()
    {
        var hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return true;
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0) return true;
        return IsGameProcess(pid) ?? true;
    }

    /// <summary>プロセスの番号 pid がゲームか（一覧を取れなければ null）。</summary>
    public static bool? IsGameProcess(uint pid)
    {
        var name = ExeName(pid, out var known);
        if (!known) return null;
        return name is not null && string.Equals(Path.GetFileNameWithoutExtension(name), ProcessName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>プロセスの実行ファイルの名前（例: StarRail.exe）。一覧にないときは null。一覧を取れなければ known が false。</summary>
    private static string? ExeName(uint pid, out bool known)
    {
        known = false;
        var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == INVALID_HANDLE_VALUE)
        {
            ErrorLog.Write($"プロセスの一覧を取れませんでした（エラー {Marshal.GetLastWin32Error()}）。ゲームの画面かを確かめずに取り込みます。");
            return null;
        }
        try
        {
            var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (!Process32FirstW(snapshot, ref entry))
            {
                ErrorLog.Write($"プロセスの一覧を読めませんでした（エラー {Marshal.GetLastWin32Error()}）。ゲームの画面かを確かめずに取り込みます。");
                return null;
            }
            known = true;
            do
            {
                if (entry.th32ProcessID == pid) return entry.szExeFile;
            } while (Process32NextW(snapshot, ref entry));
            return null;
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }

    private const uint TH32CS_SNAPPROCESS = 0x2;
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref PROCESSENTRY32W entry);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(IntPtr snapshot, ref PROCESSENTRY32W entry);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
