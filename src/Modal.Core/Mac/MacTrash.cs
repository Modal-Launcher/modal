using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Modal.Core.Mac;

/// <summary>Moves files to the Trash the way Finder does, so they can be put back.</summary>
[SupportedOSPlatform("macos")]
public static class MacTrash
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    [DllImport(ObjC)] private static extern nint objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC)] private static extern nint sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC)] private static extern nint objc_autoreleasePoolPush();
    [DllImport(ObjC)] private static extern void objc_autoreleasePoolPop(nint pool);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Send(nint target, nint selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint SendText(nint target, nint selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string text);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint SendObject(nint target, nint selector, nint value);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern byte SendTrash(nint target, nint selector, nint url, nint resultingUrl, out nint error);

    /// <summary>Throws an <see cref="IOException"/> when it can't be moved there; the file is then still where it was.</summary>
    public static void Move(string path)
    {
        var pool = objc_autoreleasePoolPush();
        try
        {
            var text = SendText(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), Path.GetFullPath(path));
            var url = SendObject(objc_getClass("NSURL"), sel_registerName("fileURLWithPath:"), text);
            var manager = Send(objc_getClass("NSFileManager"), sel_registerName("defaultManager"));
            if (SendTrash(manager, sel_registerName("trashItemAtURL:resultingItemURL:error:"), url, 0, out var error) != 0) return;
            var why = error == 0 ? null
                : Marshal.PtrToStringUTF8(Send(Send(error, sel_registerName("localizedDescription")), sel_registerName("UTF8String")));
            throw new IOException(why ?? $"{Path.GetFileName(path)} couldn't be moved to the Trash.");
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }
}
