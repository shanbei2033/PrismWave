using System.Runtime.InteropServices;
using System.Text;
using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.Infrastructure.Audio;

/// <summary>Reads the active audio devices from a short lived libmpv context.</summary>
public sealed class MpvAudioOutputDeviceEnumerator : IAudioOutputDeviceEnumerator
{
    private const int MpvFormatNode = 6;
    private const int MpvFormatString = 1;
    private const int MpvFormatNodeArray = 7;
    private const int MpvFormatNodeMap = 8;

    public Task<IReadOnlyList<AudioOutputDeviceOption>> EnumerateAsync(CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<AudioOutputDeviceOption>>(
            () => Enumerate(cancellationToken), cancellationToken);

    private static IReadOnlyList<AudioOutputDeviceOption> Enumerate(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows()) return Array.Empty<AudioOutputDeviceOption>();

        var nativeDirectory = Path.Combine(AppContext.BaseDirectory, "Native");
        var libraryPath = Path.Combine(nativeDirectory, "libmpv-2.dll");
        if (!File.Exists(libraryPath)) return Array.Empty<AudioOutputDeviceOption>();

        try
        {
            SetDllDirectory(nativeDirectory);
            var library = NativeLibrary.Load(libraryPath);
            try
            {
                var api = new MpvApi(library);
                var context = api.Create();
                if (context == IntPtr.Zero) return Array.Empty<AudioOutputDeviceOption>();
                try
                {
                    api.SetOptionString(context, "terminal", "no");
                    api.SetOptionString(context, "msg-level", "all=no");
                    if (api.Initialize(context) < 0) return Array.Empty<AudioOutputDeviceOption>();
                    cancellationToken.ThrowIfCancellationRequested();

                    var root = default(MpvNode);
                    if (api.GetProperty(context, "audio-device-list", MpvFormatNode, ref root) < 0)
                        return Array.Empty<AudioOutputDeviceOption>();
                    try { return ReadDevices(root); }
                    finally { api.FreeNodeContents(ref root); }
                }
                finally { api.TerminateDestroy(context); }
            }
            finally { NativeLibrary.Free(library); }
        }
        catch (DllNotFoundException) { return Array.Empty<AudioOutputDeviceOption>(); }
        catch (EntryPointNotFoundException) { return Array.Empty<AudioOutputDeviceOption>(); }
        catch (BadImageFormatException) { return Array.Empty<AudioOutputDeviceOption>(); }
    }

    private static IReadOnlyList<AudioOutputDeviceOption> ReadDevices(MpvNode root)
    {
        if (root.Format != MpvFormatNodeArray || root.Data == IntPtr.Zero)
            return Array.Empty<AudioOutputDeviceOption>();

        var list = Marshal.PtrToStructure<MpvNodeList>(root.Data);
        var devices = new List<AudioOutputDeviceOption>(Math.Max(0, list.Count));
        var nodeSize = Marshal.SizeOf<MpvNode>();
        for (var index = 0; index < list.Count; index++)
        {
            var item = Marshal.PtrToStructure<MpvNode>(IntPtr.Add(list.Values, index * nodeSize));
            if (item.Format != MpvFormatNodeMap || item.Data == IntPtr.Zero) continue;
            var map = Marshal.PtrToStructure<MpvNodeList>(item.Data);
            string? id = null;
            string? displayName = null;
            for (var field = 0; field < map.Count; field++)
            {
                var key = Marshal.ReadIntPtr(map.Keys, field * IntPtr.Size);
                var value = Marshal.PtrToStructure<MpvNode>(IntPtr.Add(map.Values, field * nodeSize));
                if (value.Format != MpvFormatString) continue;
                var name = ReadUtf8(key);
                if (name == "name") id = ReadUtf8(value.Data);
                else if (name == "description") displayName = ReadUtf8(value.Data);
            }
            if (!string.IsNullOrWhiteSpace(id))
                devices.Add(new AudioOutputDeviceOption(id, string.IsNullOrWhiteSpace(displayName) ? id : displayName));
        }
        return devices;
    }

    private static string? ReadUtf8(IntPtr value)
    {
        if (value == IntPtr.Zero) return null;
        var length = 0;
        while (Marshal.ReadByte(value, length) != 0) length++;
        var bytes = new byte[length];
        if (length > 0) Marshal.Copy(value, bytes, 0, length);
        return Encoding.UTF8.GetString(bytes);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvNode
    {
        public IntPtr Data;
        public int Format;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvNodeList
    {
        public int Count;
        public IntPtr Values;
        public IntPtr Keys;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string path);

    private sealed class MpvApi(IntPtr library)
    {
        public CreateDelegate Create { get; } = Load<CreateDelegate>(library, "mpv_create");
        public InitializeDelegate Initialize { get; } = Load<InitializeDelegate>(library, "mpv_initialize");
        public SetOptionStringDelegate SetOptionString { get; } = Load<SetOptionStringDelegate>(library, "mpv_set_option_string");
        public GetPropertyDelegate GetProperty { get; } = Load<GetPropertyDelegate>(library, "mpv_get_property");
        public FreeNodeContentsDelegate FreeNodeContents { get; } = Load<FreeNodeContentsDelegate>(library, "mpv_free_node_contents");
        public TerminateDestroyDelegate TerminateDestroy { get; } = Load<TerminateDestroyDelegate>(library, "mpv_terminate_destroy");

        private static T Load<T>(IntPtr module, string name) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(module, name));
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr CreateDelegate();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int InitializeDelegate(IntPtr context);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetOptionStringDelegate(IntPtr context,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetPropertyDelegate(IntPtr context,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, ref MpvNode data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void FreeNodeContentsDelegate(ref MpvNode node);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void TerminateDestroyDelegate(IntPtr context);
}