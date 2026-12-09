using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace HsrLoreOverlay.Ocr;

/// <summary>
/// Windows標準OCR（Windows.Media.Ocr）と、画像の受け渡し（Windows.Graphics.Imaging.SoftwareBitmap、Windows.Storage.Streams.Buffer）を、
/// WinRT の COM の関数表（vtable）から直接呼ぶ。
/// C#/WinRT の投影（Microsoft.Windows.SDK.NET.dll。配布用の exe の中で 23.7 MB）を同梱しないため、使う API だけをここに書く。
/// 関数表の位置と IID は Windows SDK の定義（windows.media.ocr.idl など）のとおり（C#/WinRT の投影が呼ぶ位置と照らし合わせて確かめた）。
/// 呼び出しはスレッドプールのスレッド（MTA）から行う。ここで扱う WinRT の型は、どれもスレッドを問わない（agile）。
/// </summary>
internal static class WinRtOcr
{
    /// <summary>OCR の単語。枠は読んだ画像の上の座標。</summary>
    internal readonly record struct Word(string Text, double X, double Y, double Width, double Height);

    /// <summary>OCR の結果。TextAngle は文字の傾き（度。傾いていないと判断したときは null）。Lines は行ごとの単語。</summary>
    internal sealed record Result(double? TextAngle, List<List<Word>> Lines);

    private static readonly Guid IID_IUnknown = new("00000000-0000-0000-C000-000000000046");
    private static readonly Guid IID_IAgileObject = new("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90");
    private static readonly Guid IID_IClosable = new("30D5A829-7FA4-4026-83BB-D75BAE4EA99E");
    private static readonly Guid IID_ILanguageFactory = new("9B0252AC-0C27-44F8-B792-9793FB66C63E");
    private static readonly Guid IID_IOcrEngineStatics = new("5BFFA85A-3384-3540-9940-699120D428A8");
    private static readonly Guid IID_ISoftwareBitmapStatics = new("DF0385DB-672F-4A9D-806E-C2442F343E86");
    private static readonly Guid IID_IBufferFactory = new("71AF914D-C10F-484B-BC50-14BC623B3A27");
    private static readonly Guid IID_IBufferByteAccess = new("905A0FEF-BC53-11DF-8C49-001E4FC686DA");
    /// <summary>AsyncOperationCompletedHandler&lt;OcrResult&gt;（型引数つきの IID。C#/WinRT の GuidGenerator で求めた値）。</summary>
    private static readonly Guid IID_OcrResultCompletedHandler = new("989C1371-444A-5E7E-B197-9EAAF9D2829A");

    private const int BitmapPixelFormat_Bgra8 = 87;
    private const int BitmapAlphaMode_Premultiplied = 0;

    /// <summary>その言語の OCR が Windows に入っているか。</summary>
    public static unsafe bool IsLanguageSupported(string languageTag)
    {
        nint statics = 0, language = 0;
        try
        {
            statics = GetActivationFactory("Windows.Media.Ocr.OcrEngine", IID_IOcrEngineStatics);
            language = CreateLanguage(languageTag);
            byte supported;
            // IOcrEngineStatics.IsLanguageSupported
            Check(((delegate* unmanaged[Stdcall]<nint, nint, byte*, int>)Slot(statics, 8))(statics, language, &supported));
            return supported != 0;
        }
        finally
        {
            Release(language);
            Release(statics);
        }
    }

    /// <summary>OCR エンジン（Windows.Media.Ocr.OcrEngine）。</summary>
    internal sealed class Engine
    {
        private readonly nint _engine; // IOcrEngine

        private Engine(nint engine) => _engine = engine;

        ~Engine() => Release(_engine);

        /// <summary>その言語の OCR エンジンを作る。作れなければ null。</summary>
        public static unsafe Engine? TryCreate(string languageTag)
        {
            nint statics = 0, language = 0;
            try
            {
                statics = GetActivationFactory("Windows.Media.Ocr.OcrEngine", IID_IOcrEngineStatics);
                language = CreateLanguage(languageTag);
                nint engine;
                // IOcrEngineStatics.TryCreateFromLanguage
                Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(statics, 9))(statics, language, &engine));
                return engine == 0 ? null : new Engine(engine);
            }
            finally
            {
                Release(language);
                Release(statics);
            }
        }

        /// <summary>画像を読む。画像は読み終わるまで破棄しないこと。</summary>
        public async Task<Result> RecognizeAsync(Bitmap bitmap)
        {
            var (operation, completed) = Start(bitmap);
            try
            {
                await completed.ConfigureAwait(false);
                return GetResults(operation);
            }
            finally
            {
                Release(operation);
                GC.KeepAlive(this);
            }
        }

        /// <summary>IOcrEngine.RecognizeAsync を呼び、完了の知らせを受ける準備をする。</summary>
        private unsafe (nint Operation, Task Completed) Start(Bitmap bitmap)
        {
            nint operation;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(_engine, 6))(_engine, bitmap.Pointer, &operation));
            // 知らせは WinRT のスレッドから来るので、続きの処理はそのスレッドで動かさない
            var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var handler = CompletedHandler.Create(completed);
            try
            {
                // IAsyncOperation<OcrResult>.put_Completed（すでに終わっていれば、この中で知らせが来る）
                var hr = ((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(operation, 6))(operation, handler);
                if (hr < 0)
                {
                    Release(operation);
                    Check(hr);
                }
            }
            finally
            {
                Release(handler);
            }
            return (operation, completed.Task);
        }

        /// <summary>IAsyncOperation&lt;OcrResult&gt;.GetResults で結果を受け取り、行と単語を読み出す。失敗していれば例外。</summary>
        private static unsafe Result GetResults(nint operation)
        {
            nint result;
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(operation, 8))(operation, &result));
            try
            {
                return ReadResult(result);
            }
            finally
            {
                Release(result);
            }
        }

        private static unsafe Result ReadResult(nint result)
        {
            double? angle = null;
            nint angleRef;
            // IOcrResult.get_TextAngle（IReference<double>。null のこともある）
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(result, 7))(result, &angleRef));
            if (angleRef != 0)
            {
                try
                {
                    double value;
                    Check(((delegate* unmanaged[Stdcall]<nint, double*, int>)Slot(angleRef, 6))(angleRef, &value));
                    angle = value;
                }
                finally
                {
                    Release(angleRef);
                }
            }

            nint lines;
            // IOcrResult.get_Lines（IVectorView<OcrLine>）
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(result, 6))(result, &lines));
            try
            {
                var lineCount = VectorSize(lines);
                var list = new List<List<Word>>(lineCount);
                for (var i = 0; i < lineCount; i++)
                {
                    var line = VectorGetAt(lines, i);
                    try
                    {
                        list.Add(ReadWords(line));
                    }
                    finally
                    {
                        Release(line);
                    }
                }
                return new Result(angle, list);
            }
            finally
            {
                Release(lines);
            }
        }

        private static unsafe List<Word> ReadWords(nint line)
        {
            nint words;
            // IOcrLine.get_Words（IVectorView<OcrWord>）
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(line, 6))(line, &words));
            try
            {
                var count = VectorSize(words);
                var list = new List<Word>(count);
                for (var i = 0; i < count; i++)
                {
                    var word = VectorGetAt(words, i);
                    try
                    {
                        RectF box;
                        nint text;
                        // IOcrWord.get_BoundingRect、IOcrWord.get_Text
                        Check(((delegate* unmanaged[Stdcall]<nint, RectF*, int>)Slot(word, 6))(word, &box));
                        Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(word, 7))(word, &text));
                        list.Add(new Word(TakeString(text), box.X, box.Y, box.Width, box.Height));
                    }
                    finally
                    {
                        Release(word);
                    }
                }
                return list;
            }
            finally
            {
                Release(words);
            }
        }
    }

    /// <summary>
    /// 画素を書き込む一時的な領域（Windows.Storage.Streams.Buffer）。<see cref="ToBitmap"/> で OCR に渡す画像を作ったら破棄する。
    /// </summary>
    internal sealed unsafe class PixelBuffer : IDisposable
    {
        private nint _buffer; // IBuffer

        /// <summary>書き込む先の先頭。破棄するまで有効。</summary>
        public nint Address { get; }

        public PixelBuffer(int length)
        {
            nint factory = 0, byteAccess = 0;
            try
            {
                factory = GetActivationFactory("Windows.Storage.Streams.Buffer", IID_IBufferFactory);
                nint buffer;
                // IBufferFactory.Create、IBuffer.put_Length
                Check(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(factory, 6))(factory, (uint)length, &buffer));
                _buffer = buffer;
                Check(((delegate* unmanaged[Stdcall]<nint, uint, int>)Slot(_buffer, 8))(_buffer, (uint)length));
                Check(Marshal.QueryInterface(_buffer, IID_IBufferByteAccess, out byteAccess));
                byte* data;
                // IBufferByteAccess.Buffer
                Check(((delegate* unmanaged[Stdcall]<nint, byte**, int>)Slot(byteAccess, 3))(byteAccess, &data));
                Address = (nint)data;
            }
            catch
            {
                Dispose();
                throw;
            }
            finally
            {
                Release(byteAccess);
                Release(factory);
            }
        }

        /// <summary>書き込んだ画素（BGRA、幅×4バイトの行が上から並ぶ）を写して、OCR に渡す画像を作る。</summary>
        public Bitmap ToBitmap(int width, int height)
        {
            var statics = GetActivationFactory("Windows.Graphics.Imaging.SoftwareBitmap", IID_ISoftwareBitmapStatics);
            try
            {
                nint bitmap;
                // ISoftwareBitmapStatics.CreateCopyWithAlphaFromBuffer
                Check(((delegate* unmanaged[Stdcall]<nint, nint, int, int, int, int, nint*, int>)Slot(statics, 10))(
                    statics, _buffer, BitmapPixelFormat_Bgra8, width, height, BitmapAlphaMode_Premultiplied, &bitmap));
                return new Bitmap(bitmap);
            }
            finally
            {
                Release(statics);
            }
        }

        public void Dispose()
        {
            Release(_buffer);
            _buffer = 0;
        }
    }

    /// <summary>OCR に渡す画像（Windows.Graphics.Imaging.SoftwareBitmap）。</summary>
    internal sealed unsafe class Bitmap : IDisposable
    {
        public nint Pointer { get; private set; } // ISoftwareBitmap

        internal Bitmap(nint pointer) => Pointer = pointer;

        /// <summary>画素の領域をすぐに返す（IClosable.Close）。</summary>
        public void Dispose()
        {
            if (Pointer == 0) return;
            if (Marshal.QueryInterface(Pointer, IID_IClosable, out var closable) >= 0)
            {
                ((delegate* unmanaged[Stdcall]<nint, int>)Slot(closable, 6))(closable);
                Release(closable);
            }
            Release(Pointer);
            Pointer = 0;
        }
    }

    /// <summary>
    /// RecognizeAsync の完了の知らせ（AsyncOperationCompletedHandler&lt;OcrResult&gt;）を受ける COM のオブジェクト。
    /// 関数表を自前で持ち、知らせが来たら TaskCompletionSource を完了にする。どのスレッドから呼ばれてもよい（IAgileObject に応える）。
    /// </summary>
    private static unsafe class CompletedHandler
    {
        private struct Handler
        {
            public void** Vtbl;
            public int RefCount;
            public nint Completion; // TaskCompletionSource の GCHandle
        }

        // 関数表はプロセスの終わりまで使うので、解放しない（4つ分のポインターだけ）
        private static readonly void** Vtbl = CreateVtbl();

        private static void** CreateVtbl()
        {
            var vtbl = (void**)NativeMemory.Alloc((nuint)(4 * sizeof(void*)));
            vtbl[0] = (delegate* unmanaged[Stdcall]<Handler*, Guid*, void**, int>)&QueryInterface;
            vtbl[1] = (delegate* unmanaged[Stdcall]<Handler*, uint>)&AddRef;
            vtbl[2] = (delegate* unmanaged[Stdcall]<Handler*, uint>)&ReleaseHandler;
            vtbl[3] = (delegate* unmanaged[Stdcall]<Handler*, nint, int, int>)&Invoke;
            return vtbl;
        }

        /// <summary>参照カウント 1 で作る。渡し終わったら Release する。</summary>
        public static nint Create(TaskCompletionSource completion)
        {
            var handler = (Handler*)NativeMemory.Alloc((nuint)sizeof(Handler));
            handler->Vtbl = Vtbl;
            handler->RefCount = 1;
            handler->Completion = GCHandle.ToIntPtr(GCHandle.Alloc(completion));
            return (nint)handler;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int QueryInterface(Handler* self, Guid* iid, void** result)
        {
            if (*iid == IID_IUnknown || *iid == IID_OcrResultCompletedHandler || *iid == IID_IAgileObject)
            {
                Interlocked.Increment(ref self->RefCount);
                *result = self;
                return 0;
            }
            *result = null;
            return unchecked((int)0x80004002); // E_NOINTERFACE
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static uint AddRef(Handler* self) => (uint)Interlocked.Increment(ref self->RefCount);

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static uint ReleaseHandler(Handler* self)
        {
            var count = Interlocked.Decrement(ref self->RefCount);
            if (count == 0)
            {
                GCHandle.FromIntPtr(self->Completion).Free();
                NativeMemory.Free(self);
            }
            return (uint)count;
        }

        /// <summary>完了（成功・取り消し・失敗のどれでも）。結果は GetResults で受け取る（失敗ならそこで例外になる）。</summary>
        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int Invoke(Handler* self, nint asyncInfo, int status)
        {
            ((TaskCompletionSource)GCHandle.FromIntPtr(self->Completion).Target!).TrySetResult();
            return 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectF
    {
        public float X, Y, Width, Height;
    }

    private static unsafe nint CreateLanguage(string languageTag)
    {
        var factory = GetActivationFactory("Windows.Globalization.Language", IID_ILanguageFactory);
        var tag = CreateHString(languageTag);
        try
        {
            nint language;
            // ILanguageFactory.CreateLanguage
            Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(factory, 6))(factory, tag, &language));
            return language;
        }
        finally
        {
            WindowsDeleteString(tag);
            Release(factory);
        }
    }

    private static nint GetActivationFactory(string className, in Guid iid)
    {
        var name = CreateHString(className);
        try
        {
            Check(RoGetActivationFactory(name, iid, out var factory));
            return factory;
        }
        finally
        {
            WindowsDeleteString(name);
        }
    }

    /// <summary>IVectorView&lt;T&gt;.get_Size</summary>
    private static unsafe int VectorSize(nint vector)
    {
        uint size;
        Check(((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(vector, 7))(vector, &size));
        return (int)size;
    }

    /// <summary>IVectorView&lt;T&gt;.GetAt（受け取った側が Release する）</summary>
    private static unsafe nint VectorGetAt(nint vector, int index)
    {
        nint item;
        Check(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(vector, 6))(vector, (uint)index, &item));
        return item;
    }

    /// <summary>関数表の index 番目の関数（0〜2 は IUnknown、3〜5 は IInspectable）。</summary>
    private static unsafe void* Slot(nint obj, int index) => (*(void***)obj)[index];

    private static void Check(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    private static void Release(nint obj)
    {
        if (obj != 0) Marshal.Release(obj);
    }

    private static nint CreateHString(string value)
    {
        Check(WindowsCreateString(value, value.Length, out var hstring));
        return hstring;
    }

    /// <summary>HSTRING を string にして、HSTRING は解放する。</summary>
    private static unsafe string TakeString(nint hstring)
    {
        if (hstring == 0) return "";
        try
        {
            uint length;
            var buffer = WindowsGetStringRawBuffer(hstring, &length);
            return new string(buffer, 0, (int)length);
        }
        finally
        {
            WindowsDeleteString(hstring);
        }
    }

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(nint activatableClassId, in Guid iid, out nint factory);

    [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string sourceString, int length, out nint hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(nint hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern unsafe char* WindowsGetStringRawBuffer(nint hstring, uint* length);
}
