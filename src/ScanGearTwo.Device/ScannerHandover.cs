using System;
using System.Threading;

namespace ScanGearTwo.Device
{
    /// <summary>
    /// How the app and ScanGearTwo Tasti (the front buttons while the app is closed) pass each other the scanner, which
    /// only one process can open. The app holds the mutex <see cref="AppName"/> while it runs. When it opens it sets the
    /// event <see cref="WantedName"/>; the helper closes the scanner and answers with <see cref="ReleasedName"/>, then
    /// waits for the mutex, that is for the app to close, and opens the scanner again.
    /// </summary>
    public static class ScannerHandover
    {
        private const string AppName = @"Local\ScanGearTwo.App";
        private const string WantedName = @"Local\ScanGearTwo.ScannerWanted";
        private const string ReleasedName = @"Local\ScanGearTwo.ScannerReleased";
        private const string QuitName = @"Local\ScanGearTwo.TastiQuit";

        /// <summary>
        /// App side, at start: the mutex that says the app runs, owned by the calling thread (release it there at the
        /// end), or null if another window of the app is open. A moment's wait covers the helper, which takes the mutex
        /// for an instant after an app closes, and an app that ended without letting it go.
        /// </summary>
        public static Mutex ClaimApp()
        {
            var m = new Mutex(true, AppName, out bool created);
            if (created) return m;
            try
            {
                if (m.WaitOne(TimeSpan.FromSeconds(2))) return m;
            }
            catch (AbandonedMutexException)
            {
                return m;
            }
            m.Dispose();
            return null;
        }

        /// <summary>
        /// App side: asks the helper, if it runs, to let the scanner go, and waits for it. False if it did not answer
        /// in time; the scanner may then still be busy for a while.
        /// </summary>
        public static bool TakeFromHelper(TimeSpan timeout)
        {
            if (!EventWaitHandle.TryOpenExisting(WantedName, out var wanted)) return true;
            using (wanted)
            using (var released = new EventWaitHandle(false, EventResetMode.AutoReset, ReleasedName))
            {
                released.Reset();
                wanted.Set();
                return released.WaitOne(timeout);
            }
        }

        /// <summary>App side: whether ScanGearTwo Tasti runs.</summary>
        public static bool HelperRuns()
        {
            if (!EventWaitHandle.TryOpenExisting(QuitName, out var quit)) return false;
            quit.Dispose();
            return true;
        }

        /// <summary>App side: tells ScanGearTwo Tasti, if it runs, to close.</summary>
        public static void QuitHelper()
        {
            if (!EventWaitHandle.TryOpenExisting(QuitName, out var quit)) return;
            using (quit) quit.Set();
        }

        /// <summary>Helper side: the event that tells it to close (<see cref="QuitHelper"/>); it can set it itself.</summary>
        public static EventWaitHandle HelperQuitEvent() => new EventWaitHandle(false, EventResetMode.ManualReset, QuitName);

        /// <summary>
        /// Helper side: runs <paramref name="watcher"/> whenever the app is closed, until <paramref name="quit"/> is set.
        /// <paramref name="watching"/> hears each change: true when the helper holds the scanner, false when the app does.
        /// </summary>
        public static void WatchWhileAppClosed(ButtonWatcher watcher, WaitHandle quit, Action<bool> watching = null)
        {
            using (var wanted = new EventWaitHandle(false, EventResetMode.AutoReset, WantedName))
            using (var released = new EventWaitHandle(false, EventResetMode.AutoReset, ReleasedName))
            {
                while (true)
                {
                    // Before the look for the app: an app that opens after it still finds the request heard.
                    wanted.Reset();
                    if (Mutex.TryOpenExisting(AppName, out var app))
                    {
                        using (app)
                        {
                            watching?.Invoke(false);
                            int k;
                            try { k = WaitHandle.WaitAny(new WaitHandle[] { quit, app }); }
                            catch (AbandonedMutexException) { k = 1; }   // the app ended without letting it go
                            if (k == 0) return;
                            app.ReleaseMutex();
                        }
                        continue;
                    }
                    watcher.Start();
                    watching?.Invoke(true);
                    int which = WaitHandle.WaitAny(new WaitHandle[] { quit, wanted });
                    watcher.Stop();
                    if (which == 0) return;
                    released.Set();
                }
            }
        }
    }
}
