using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using static ScanGearTwo.Usb.NativeMethods;

namespace ScanGearTwo.Usb
{
    /// <summary>
    /// What the transports have in common: every request is overlapped, waited for with a timeout and, on timeout or
    /// error, cancelled and waited for again before its buffer and OVERLAPPED are freed. A transport supplies only the
    /// system calls that start a request, get its result and cancel it.
    /// </summary>
    public abstract unsafe class OverlappedTransport : IScannerTransport
    {
        protected static readonly TimeSpan ControlTimeout = TimeSpan.FromSeconds(10);

        private readonly ManualResetEvent _event = new ManualResetEvent(false);

        public DeviceIdentity Identity { get; protected set; }

        public abstract void ControlWrite(ushort request, ushort index, byte[] data);

        public abstract byte[] ControlRead(ushort request, ushort index, int length);

        /// <summary>Starts a bulk OUT on 0x02; false with the Win32 error set, as WriteFile.</summary>
        protected abstract bool StartBulkWrite(byte* buffer, uint count, NativeOverlapped* ov);

        /// <summary>Starts a bulk IN on 0x81; false with the Win32 error set, as ReadFile.</summary>
        protected abstract bool StartBulkRead(byte* buffer, uint count, NativeOverlapped* ov);

        protected abstract bool GetResult(NativeOverlapped* ov, out uint transferred, bool wait);

        protected abstract void Cancel(NativeOverlapped* ov);

        public void BulkWrite(byte[] buffer, int offset, int count, TimeSpan timeout)
        {
            CheckRange(buffer, offset, count);
            int n;
            var ov = NewOverlapped();
            try
            {
                fixed (byte* p = buffer)
                    n = Complete(StartBulkWrite(p + offset, (uint)count, ov), ov, timeout);
            }
            finally
            {
                Marshal.FreeHGlobal((IntPtr)ov);
            }
            if (n != count) throw new System.IO.IOException($"Bulk OUT: scritti {n} byte su {count}");
        }

        public int BulkRead(byte[] buffer, int offset, int count, TimeSpan timeout)
        {
            CheckRange(buffer, offset, count);
            var ov = NewOverlapped();
            try
            {
                fixed (byte* p = buffer)
                    return Complete(StartBulkRead(p + offset, (uint)count, ov), ov, timeout);
            }
            finally
            {
                Marshal.FreeHGlobal((IntPtr)ov);
            }
        }

        public void BulkReadStream(long total, int chunk, int depth, TimeSpan timeout, Action<byte[], int> sink)
        {
            if (sink == null) throw new ArgumentNullException(nameof(sink));
            if (total <= 0) throw new ArgumentOutOfRangeException(nameof(total));
            if (chunk <= 0 || chunk % 512 != 0) throw new ArgumentOutOfRangeException(nameof(chunk));
            long count = (total + chunk - 1) / chunk;
            depth = (int)Math.Max(1, Math.Min(depth, count));
            int Size(long block) => (int)Math.Min(chunk, total - block * chunk);

            var events = new ManualResetEvent[depth];
            var slots = new NativeOverlapped*[depth];
            var buffers = new byte[depth][];
            var pins = new GCHandle[depth];
            var pending = new bool[depth];
            bool failed = true;
            try
            {
                for (int i = 0; i < depth; i++)
                {
                    events[i] = new ManualResetEvent(false);
                    slots[i] = (NativeOverlapped*)Marshal.AllocHGlobal(sizeof(NativeOverlapped));
                    buffers[i] = new byte[chunk];
                    pins[i] = GCHandle.Alloc(buffers[i], GCHandleType.Pinned);
                }

                void Issue(long block)
                {
                    int slot = (int)(block % depth);
                    var o = slots[slot];
                    *o = default;
                    events[slot].Reset();
                    o->EventHandle = events[slot].SafeWaitHandle.DangerousGetHandle();
                    if (!StartBulkRead((byte*)pins[slot].AddrOfPinnedObject(), (uint)Size(block), o))
                    {
                        int e = Marshal.GetLastWin32Error();
                        if (e != ERROR_IO_PENDING) throw new Win32Exception(e);
                    }
                    pending[slot] = true;
                }

                uint ms = (uint)Math.Min(timeout.TotalMilliseconds, uint.MaxValue - 1);
                long issued = 0;
                for (; issued < depth; issued++) Issue(issued);
                for (long done = 0; done < count; done++)
                {
                    int s = (int)(done % depth);
                    var ov = slots[s];
                    if (WaitForSingleObject(ov->EventHandle, ms) == WAIT_TIMEOUT)
                        throw new TimeoutException($"Nessun dato dallo scanner entro {timeout.TotalSeconds:0} s");
                    pending[s] = false;
                    if (!GetResult(ov, out uint n, false))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    if (n != Size(done))
                        throw new System.IO.IOException($"Bulk IN: blocco {done} di {n} byte invece di {Size(done)}");
                    sink(buffers[s], (int)n);
                    // The slot is free again: keep the queue full, blocks done + 1 .. done + depth are requested.
                    if (issued < count) Issue(issued++);
                }
                failed = false;
            }
            finally
            {
                // After an error, requests still pending must end before their buffer and OVERLAPPED are freed.
                if (failed)
                    for (int i = 0; i < depth; i++)
                        if (pending[i])
                        {
                            Cancel(slots[i]);
                            GetResult(slots[i], out _, true);
                        }
                for (int i = 0; i < depth; i++)
                {
                    if (slots[i] != null) Marshal.FreeHGlobal((IntPtr)slots[i]);
                    events[i]?.Dispose();
                    if (pins[i].IsAllocated) pins[i].Free();
                }
            }
        }

        protected static void CheckRange(byte[] buffer, int offset, int count)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            if (offset < 0 || count <= 0 || offset + count > buffer.Length) throw new ArgumentOutOfRangeException(nameof(count));
        }

        /// <summary>OVERLAPPED in unmanaged memory, so it cannot move while the request runs. Free with FreeHGlobal.</summary>
        protected NativeOverlapped* NewOverlapped()
        {
            var ov = (NativeOverlapped*)Marshal.AllocHGlobal(sizeof(NativeOverlapped));
            *ov = default;
            _event.Reset();
            ov->EventHandle = _event.SafeWaitHandle.DangerousGetHandle();
            return ov;
        }

        /// <summary>
        /// Waits for a request started with <paramref name="ov"/> and returns the bytes transferred. It returns
        /// only once the request has finished or been cancelled, so the caller's pinned buffers stay valid.
        /// </summary>
        protected int Complete(bool started, NativeOverlapped* ov, TimeSpan timeout)
        {
            if (!started)
            {
                int e = Marshal.GetLastWin32Error();
                if (e != ERROR_IO_PENDING) throw new Win32Exception(e);
            }

            uint ms = (uint)Math.Min(timeout.TotalMilliseconds, uint.MaxValue - 1);
            if (WaitForSingleObject(ov->EventHandle, ms) == WAIT_TIMEOUT)
            {
                Cancel(ov);
                GetResult(ov, out _, true);
                throw new TimeoutException($"Nessuna risposta dallo scanner entro {timeout.TotalSeconds:0} s");
            }
            if (!GetResult(ov, out uint transferred, false))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return (int)transferred;
        }

        public virtual void Dispose() => _event.Dispose();
    }
}
