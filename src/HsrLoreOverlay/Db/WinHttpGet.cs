using System.Runtime.InteropServices;

namespace HsrLoreOverlay.Db;

/// <summary>
/// HTTP(S) の GET の応答の本文を読むストリーム。Windows の WinHTTP を呼んだスレッドで同期的に使う。
/// System.Net.Http（HttpClient）を使うと、取得のあとも I/O の待ち受けやタイマーのスレッドが常駐し、メモリも多く残る
/// （2026-12-07 の計測で、HTTPS の GET 1回のあと、HttpClient はスレッド +10・プライベートメモリ +3.8 MB、WinHTTP は +3・+0.9 MB）。
/// 待機中の軽さを保つため、Windows の部品を直接呼ぶ。閉じたあとに残るのは、Windows のスレッドプールの待機中のスレッド（CPU 0）だけ。
/// WinHTTP の待ち時間の指定は数秒単位で切り上がるので、時間どおりに打ち切るには、別のスレッドから CancellationToken で止める。
/// </summary>
internal sealed class WinHttpGet : Stream
{
    private IntPtr _session, _connect, _request;
    private readonly long _deadline;
    private readonly CancellationToken _cancel;
    private readonly CancellationTokenRegistration _registration;

    /// <summary>HTTP の状態コード（200 など）。</summary>
    public int StatusCode { get; }

    /// <param name="deadline">打ち切る時刻（Environment.TickCount64）。名前解決・接続・送受信の待ちも、残りの時間までにする（WinHTTP が切り上げるので目安）。</param>
    /// <param name="cancel">止めると、待っている通信をすぐに打ち切る（別のスレッドから止める）。</param>
    public WinHttpGet(Uri uri, long deadline, CancellationToken cancel)
    {
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) throw new ArgumentException($"http か https の URL ではありません: {uri}");
        _deadline = deadline;
        _cancel = cancel;
        try
        {
            _session = Check(WinHttpOpen("hsr-lore-overlay", WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY, null, null, 0), "WinHttpOpen");
            _connect = Check(WinHttpConnect(_session, uri.IdnHost, (ushort)uri.Port, 0), "WinHttpConnect");
            var flags = WINHTTP_FLAG_REFRESH | (uri.Scheme == Uri.UriSchemeHttps ? WINHTTP_FLAG_SECURE : 0);
            _request = Check(WinHttpOpenRequest(_connect, "GET", uri.PathAndQuery, null, null, IntPtr.Zero, flags), "WinHttpOpenRequest");
            // 止められたら要求の handle を閉じる（WinHTTP の決まった止め方。待っている呼び出しはすぐに失敗で戻る）。すでに止められていれば、ここで閉じる
            _registration = cancel.Register(Abort);
            var remaining = Remaining();
            Check(WinHttpSetTimeouts(_request, remaining, remaining, remaining, remaining), "WinHttpSetTimeouts");
            Check(WinHttpSendRequest(_request, IntPtr.Zero, 0, IntPtr.Zero, 0, 0, IntPtr.Zero), "WinHttpSendRequest");
            Check(WinHttpReceiveResponse(_request, IntPtr.Zero), "WinHttpReceiveResponse");

            uint status = 0, size = sizeof(uint);
            Check(WinHttpQueryHeaders(_request, WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER, IntPtr.Zero, ref status, ref size, IntPtr.Zero), "WinHttpQueryHeaders");
            StatusCode = (int)status;
        }
        catch
        {
            Close();
            throw;
        }
    }

    /// <summary>残りの時間（ミリ秒）。過ぎていたか止められていたら、時間切れの例外。</summary>
    private int Remaining()
    {
        if (_cancel.IsCancellationRequested) throw new TimeoutException("時間切れです。");
        var ms = _deadline - Environment.TickCount64;
        if (ms <= 0) throw new TimeoutException("時間切れです。");
        return (int)Math.Min(ms, int.MaxValue);
    }

    public override int Read(Span<byte> buffer)
    {
        if (buffer.IsEmpty) return 0;
        Remaining();
        var request = _request;
        ObjectDisposedException.ThrowIf(request == IntPtr.Zero, this);
        Check(WinHttpReadData(request, ref MemoryMarshal.GetReference(buffer), (uint)buffer.Length, out var read), "WinHttpReadData");
        return (int)read;
    }

    /// <summary>要求の handle を閉じて、待っている通信を打ち切る（どのスレッドから呼んでもよい。閉じるのは1回だけ）。</summary>
    private void Abort()
    {
        var request = Interlocked.Exchange(ref _request, IntPtr.Zero);
        if (request != IntPtr.Zero) WinHttpCloseHandle(request);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        _registration.Dispose(); // 止める処理が走っていれば、終わるまで待つ
        Abort();
        if (_connect != IntPtr.Zero) WinHttpCloseHandle(_connect);
        if (_session != IntPtr.Zero) WinHttpCloseHandle(_session);
        _connect = _session = IntPtr.Zero;
        base.Dispose(disposing);
    }

    private IntPtr Check(IntPtr handle, string function) => handle != IntPtr.Zero ? handle : throw Error(function);

    private void Check(bool ok, string function)
    {
        if (!ok) throw Error(function);
    }

    private Exception Error(string function)
    {
        var code = Marshal.GetLastPInvokeError();
        if (_cancel.IsCancellationRequested) return new TimeoutException("時間切れです。");
        return code switch
        {
            ERROR_WINHTTP_TIMEOUT => new TimeoutException("時間切れです。"),
            ERROR_WINHTTP_NAME_NOT_RESOLVED => new IOException($"サーバーの名前を解決できません（オフラインの可能性。WinHTTP {code}）。"),
            ERROR_WINHTTP_CANNOT_CONNECT => new IOException($"サーバーに接続できません（WinHTTP {code}）。"),
            _ => new IOException($"通信に失敗しました（{function}、エラー {code}）。"),
        };
    }

    private const uint WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY = 4;
    private const uint WINHTTP_FLAG_REFRESH = 0x00000100;
    private const uint WINHTTP_FLAG_SECURE = 0x00800000;
    private const uint WINHTTP_QUERY_STATUS_CODE = 19;
    private const uint WINHTTP_QUERY_FLAG_NUMBER = 0x20000000;
    private const int ERROR_WINHTTP_TIMEOUT = 12002;
    private const int ERROR_WINHTTP_NAME_NOT_RESOLVED = 12007;
    private const int ERROR_WINHTTP_CANNOT_CONNECT = 12029;

    [DllImport("winhttp.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr WinHttpOpen(string? userAgent, uint accessType, string? proxyName, string? proxyBypass, uint flags);

    [DllImport("winhttp.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr WinHttpConnect(IntPtr session, string serverName, ushort serverPort, uint reserved);

    [DllImport("winhttp.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr WinHttpOpenRequest(IntPtr connect, string verb, string objectName, string? version, string? referrer, IntPtr acceptTypes, uint flags);

    [DllImport("winhttp.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WinHttpSetTimeouts(IntPtr handle, int resolveTimeout, int connectTimeout, int sendTimeout, int receiveTimeout);

    [DllImport("winhttp.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WinHttpSendRequest(IntPtr request, IntPtr headers, uint headersLength, IntPtr optional, uint optionalLength, uint totalLength, IntPtr context);

    [DllImport("winhttp.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WinHttpReceiveResponse(IntPtr request, IntPtr reserved);

    [DllImport("winhttp.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WinHttpQueryHeaders(IntPtr request, uint infoLevel, IntPtr name, ref uint buffer, ref uint bufferLength, IntPtr index);

    [DllImport("winhttp.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WinHttpReadData(IntPtr request, ref byte buffer, uint numberOfBytesToRead, out uint numberOfBytesRead);

    [DllImport("winhttp.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WinHttpCloseHandle(IntPtr handle);
}
