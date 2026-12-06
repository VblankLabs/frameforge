using System.Runtime.InteropServices;
using System.Text;

namespace FrameForge.Media.Mpv;

public enum MpvFormat
{
    None = 0,
    String = 1,
    OsdString = 2,
    Flag = 3,
    Int64 = 4,
    Double = 5,
    Node = 6
}

public enum MpvEventId
{
    None = 0,
    Shutdown = 1,
    LogMessage = 2,
    GetPropertyReply = 3,
    SetPropertyReply = 4,
    CommandReply = 5,
    StartFile = 6,
    EndFile = 7,
    FileLoaded = 8,
    VideoReconfig = 17,
    AudioReconfig = 18,
    Seek = 20,
    PlaybackRestart = 21,
    PropertyChange = 22
}

public enum MpvRenderParamType
{
    Invalid = 0,
    ApiType = 1,
    OpenGlInitParams = 2,
    OpenGlFbo = 3,
    FlipY = 4,
    Depth = 5,
    AdvancedControl = 10,
    BlockForTargetTime = 12,
    SkipRendering = 13
}

[StructLayout(LayoutKind.Sequential)]
public struct MpvRenderParam
{
    public MpvRenderParamType Type;
    public nint Data;
}

[StructLayout(LayoutKind.Sequential)]
public struct MpvOpenGlInitParams
{
    public nint GetProcAddress;
    public nint GetProcAddressCtx;
}

[StructLayout(LayoutKind.Sequential)]
public struct MpvOpenGlFbo
{
    public int Fbo;
    public int W;
    public int H;
    public int InternalFormat;
}

[StructLayout(LayoutKind.Sequential)]
public struct MpvEvent
{
    public MpvEventId EventId;
    public int Error;
    public ulong ReplyUserdata;
    public nint Data;
}

[StructLayout(LayoutKind.Sequential)]
public struct MpvEventProperty
{
    public nint Name;
    public MpvFormat Format;
    public nint Data;
}

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
public delegate nint MpvGetProcAddressDelegate(nint ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
public delegate void MpvRenderUpdateCallbackDelegate(nint ctx);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
public delegate void MpvWakeupCallbackDelegate(nint ctx);

/// <summary>
/// Minimal, clean P/Invoke surface for libmpv v2 client + OpenGL render API.
/// </summary>
public static unsafe class LibMpvNative
{
    private const string LibName = "mpv";

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint mpv_create();

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_initialize(nint ctx);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_terminate_destroy(nint ctx);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_set_option_string(nint ctx, byte* name, byte* data);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_set_property_string(nint ctx, byte* name, byte* data);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_set_property(nint ctx, byte* name, MpvFormat format, void* data);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_get_property(nint ctx, byte* name, MpvFormat format, void* data);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_observe_property(nint ctx, ulong replyUserdata, byte* name, MpvFormat format);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_command(nint ctx, byte** args);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_command_async(nint ctx, ulong replyUserdata, byte** args);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern MpvEvent* mpv_wait_event(nint ctx, double timeout);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_set_wakeup_callback(nint ctx, nint cb, nint d);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint mpv_error_string(int error);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_render_context_create(out nint res, nint mpv, MpvRenderParam* parameters);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_render_context_set_update_callback(nint ctx, nint callback, nint callbackCtx);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_render_context_render(nint ctx, MpvRenderParam* parameters);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_render_context_report_swap(nint ctx);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern ulong mpv_render_context_update(nint ctx);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_render_context_free(nint ctx);

    public static string GetErrorString(int code)
    {
        var ptr = mpv_error_string(code);
        return ptr == nint.Zero ? $"mpv error {code}" : Marshal.PtrToStringUTF8(ptr) ?? $"mpv error {code}";
    }

    public static int SetOptionString(nint ctx, string name, string value)
    {
        var nBytes = ToUtf8NullTerminated(name);
        var vBytes = ToUtf8NullTerminated(value);
        fixed (byte* np = nBytes)
        fixed (byte* vp = vBytes)
            return mpv_set_option_string(ctx, np, vp);
    }

    public static int SetPropertyDouble(nint ctx, string name, double value)
    {
        var nBytes = ToUtf8NullTerminated(name);
        fixed (byte* np = nBytes)
            return mpv_set_property(ctx, np, MpvFormat.Double, &value);
    }

    public static int SetPropertyFlag(nint ctx, string name, bool value)
    {
        var flag = value ? 1 : 0;
        var nBytes = ToUtf8NullTerminated(name);
        fixed (byte* np = nBytes)
            return mpv_set_property(ctx, np, MpvFormat.Flag, &flag);
    }

    public static bool TryGetPropertyDouble(nint ctx, string name, out double value)
    {
        double temp = 0;
        var nBytes = ToUtf8NullTerminated(name);
        fixed (byte* np = nBytes)
        {
            var err = mpv_get_property(ctx, np, MpvFormat.Double, &temp);
            value = temp;
            return err >= 0;
        }
    }

    public static bool TryGetPropertyInt64(nint ctx, string name, out long value)
    {
        long temp = 0;
        var nBytes = ToUtf8NullTerminated(name);
        fixed (byte* np = nBytes)
        {
            var err = mpv_get_property(ctx, np, MpvFormat.Int64, &temp);
            value = temp;
            return err >= 0;
        }
    }

    public static bool TryGetPropertyFlag(nint ctx, string name, out bool value)
    {
        int temp = 0;
        var nBytes = ToUtf8NullTerminated(name);
        fixed (byte* np = nBytes)
        {
            var err = mpv_get_property(ctx, np, MpvFormat.Flag, &temp);
            value = temp != 0;
            return err >= 0;
        }
    }

    public static int ObserveProperty(nint ctx, ulong userdata, string name, MpvFormat format)
    {
        var nBytes = ToUtf8NullTerminated(name);
        fixed (byte* np = nBytes)
            return mpv_observe_property(ctx, userdata, np, format);
    }

    public static int Command(nint ctx, params string[] args)
    {
        var buffers = args.Select(ToUtf8NullTerminated).ToArray();
        var handles = buffers.Select(b => GCHandle.Alloc(b, GCHandleType.Pinned)).ToArray();
        try
        {
            var ptrs = stackalloc byte*[args.Length + 1];
            for (var i = 0; i < args.Length; i++)
                ptrs[i] = (byte*)handles[i].AddrOfPinnedObject();
            ptrs[args.Length] = null;
            return mpv_command(ctx, ptrs);
        }
        finally
        {
            foreach (var h in handles) h.Free();
        }
    }

    public static int CommandAsync(nint ctx, ulong replyUserdata, params string[] args)
    {
        var buffers = args.Select(ToUtf8NullTerminated).ToArray();
        var handles = buffers.Select(b => GCHandle.Alloc(b, GCHandleType.Pinned)).ToArray();
        try
        {
            var ptrs = stackalloc byte*[args.Length + 1];
            for (var i = 0; i < args.Length; i++)
                ptrs[i] = (byte*)handles[i].AddrOfPinnedObject();
            ptrs[args.Length] = null;
            return mpv_command_async(ctx, replyUserdata, ptrs);
        }
        finally
        {
            foreach (var h in handles) h.Free();
        }
    }

    private static byte[] ToUtf8NullTerminated(string text)
    {
        var count = Encoding.UTF8.GetByteCount(text);
        var buf = new byte[count + 1];
        Encoding.UTF8.GetBytes(text, buf);
        buf[count] = 0;
        return buf;
    }
}
