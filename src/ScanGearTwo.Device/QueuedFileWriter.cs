using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;

namespace ScanGearTwo.Device
{
    /// <summary>
    /// Writes the blocks of a read to a file from a thread of its own, with up to a given amount waiting in memory.
    /// The bulk reads must never wait: when Windows flushes its cache a write can block for over a second, the buffer
    /// of the scanner (about 1.5 MB at 3200 dpi) fills up, and the scanner stops and backs up for about 6 s; at the
    /// restart the image shows a faint seam (2/11/2026, 3200 dpi over the whole glass).
    /// <para>
    /// The data are gathered in 1 MB buffers, which live in the large object heap: the garbage collector does not
    /// move them. With 64 KB buffers it copied hundreds of MB at every collection and stopped the reading thread for
    /// 40–150 ms, enough to make the scanner back up.
    /// </para>
    /// </summary>
    internal sealed class QueuedFileWriter : IDisposable
    {
        private const int BufferSize = 1 << 20;

        private readonly FileStream _file;
        private readonly BlockingCollection<(byte[] Buffer, int Count)> _queue;
        private readonly ConcurrentBag<byte[]> _free = new ConcurrentBag<byte[]>();
        private readonly Thread _thread;
        private volatile Exception _error;
        private byte[] _current;
        private int _fill;

        public QueuedFileWriter(string path, long capacity)
        {
            _file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16);
            _queue = new BlockingCollection<(byte[], int)>((int)Math.Max(2, capacity / BufferSize));
            _thread = new Thread(Run) { IsBackground = true, Name = "Scrittura del file grezzo" };
            _thread.Start();
        }

        /// <summary>Copies the data into the current buffer and queues it when full. Waits only when the queue is full.</summary>
        public void Write(byte[] buffer, int count)
        {
            if (_error != null) throw new IOException("Scrittura del file grezzo fallita.", _error);
            for (int done = 0; done < count; )
            {
                if (_current == null)
                {
                    if (!_free.TryTake(out _current)) _current = new byte[BufferSize];
                    _fill = 0;
                }
                int n = Math.Min(count - done, BufferSize - _fill);
                Buffer.BlockCopy(buffer, done, _current, _fill, n);
                _fill += n;
                done += n;
                if (_fill == BufferSize) Flush();
            }
        }

        private void Flush()
        {
            if (_current == null || _fill == 0) return;
            _queue.Add((_current, _fill));
            _current = null;
        }

        /// <summary>Waits until every queued block is on disk.</summary>
        public void Finish()
        {
            Flush();
            _queue.CompleteAdding();
            _thread.Join();
            _file.Flush();
            if (_error != null) throw new IOException("Scrittura del file grezzo fallita.", _error);
        }

        private void Run()
        {
            foreach (var (buffer, count) in _queue.GetConsumingEnumerable())
            {
                // After an error the queue is still drained, so Write never waits forever.
                if (_error != null) continue;
                try { _file.Write(buffer, 0, count); }
                catch (Exception e) { _error = e; }
                _free.Add(buffer);
            }
        }

        public void Dispose()
        {
            if (!_queue.IsAddingCompleted) _queue.CompleteAdding();
            _thread.Join();
            _file.Dispose();
            _queue.Dispose();
        }
    }
}
