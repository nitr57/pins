namespace NINA.Equipment.SDK {

    /// <summary>
    /// pins only: guards the state that all users of the system library libhidapi-hidraw.so share.
    /// hidapi keeps its last error in one unprotected global, and hid_enumerate and hid_open_path free and replace it.
    /// The Oasis focuser and filter wheel SDKs call both during a scan, and those scans run at the same time after a
    /// start or a profile change. Without a common lock the text is freed twice, which aborts the whole process.
    /// The Windows builds of NINA use other SDK binaries, hence this is kept out of the files shared with upstream.
    /// </summary>
    internal static class HidApiLock {
        internal static readonly object SyncRoot = new object();
    }
}
