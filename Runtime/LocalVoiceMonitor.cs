using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;

namespace POGVoiceChanger.Runtime
{
    internal sealed class LocalVoiceMonitor
    {
        private const int SampleRate = 48000;
        private const int MaximumFrameSamples = 8192;
        private const int MaximumQueuedFrames = 8;
        private const int OutputBufferCount = 4;
        private const uint WaveMapper = 0xFFFFFFFF;
        private const uint WaveHeaderDone = 0x00000001;

        private readonly ConcurrentQueue<short[]> _frames = new ConcurrentQueue<short[]>();
        private readonly AutoResetEvent _signal = new AutoResetEvent(false);
        private int _queuedFrames;
        private int _enabled;
        private int _faulted;
        private string? _pendingError;
        private Thread? _worker;

        public string? TakeError()
        {
            return Interlocked.Exchange(ref _pendingError, null);
        }

        public void SetEnabled(bool enabled)
        {
            if (Volatile.Read(ref _faulted) != 0)
            {
                enabled = false;
            }

            int newState = enabled ? 1 : 0;
            if (Interlocked.Exchange(ref _enabled, newState) == newState)
            {
                return;
            }

            if (enabled && _worker == null)
            {
                _worker = new Thread(PlaybackWorker)
                {
                    IsBackground = true,
                    Name = "POGVoiceChanger voice monitor"
                };
                _worker.Start();
            }

            if (!enabled)
            {
                ClearQueuedFrames();
            }

            _signal.Set();
        }

        public void Enqueue(float[] samples, int sampleCount)
        {
            if (Volatile.Read(ref _enabled) == 0
                || sampleCount <= 0
                || sampleCount > MaximumFrameSamples)
            {
                return;
            }

            if (Interlocked.Increment(ref _queuedFrames) > MaximumQueuedFrames)
            {
                Interlocked.Decrement(ref _queuedFrames);
                return;
            }

            try
            {
                short[] frame = new short[sampleCount];
                for (int index = 0; index < sampleCount; index++)
                {
                    float sample = samples[index];
                    if (float.IsNaN(sample) || float.IsInfinity(sample))
                    {
                        sample = 0f;
                    }

                    sample = Math.Clamp(sample, -1f, 1f);
                    frame[index] = (short)Math.Round(sample * (sample < 0f ? 32768f : 32767f));
                }

                _frames.Enqueue(frame);
                _signal.Set();
            }
            catch
            {
                Interlocked.Decrement(ref _queuedFrames);
                throw;
            }
        }

        private void PlaybackWorker()
        {
            IntPtr waveOut = IntPtr.Zero;
            OutputBuffer[] buffers = Array.Empty<OutputBuffer>();

            try
            {
                while (Volatile.Read(ref _faulted) == 0)
                {
                    if (Volatile.Read(ref _enabled) == 0)
                    {
                        if (waveOut != IntPtr.Zero)
                        {
                            CloseOutput(waveOut, buffers);
                            waveOut = IntPtr.Zero;
                            buffers = Array.Empty<OutputBuffer>();
                        }

                        ClearQueuedFrames();
                        _signal.WaitOne(250);
                        continue;
                    }

                    if (waveOut == IntPtr.Zero)
                    {
                        waveOut = OpenOutput();
                        buffers = new OutputBuffer[OutputBufferCount];
                        PrepareBuffers(waveOut, buffers);
                    }

                    ReleaseCompletedBuffers(waveOut, buffers);
                    SubmitQueuedFrames(waveOut, buffers);
                    _signal.WaitOne(2);
                }
            }
            catch (Exception exception)
            {
                Interlocked.Exchange(ref _faulted, 1);
                Interlocked.Exchange(ref _enabled, 0);
                Interlocked.Exchange(
                    ref _pendingError,
                    $"Local voice monitor failed and has been disabled: {exception}");
            }
            finally
            {
                if (waveOut != IntPtr.Zero)
                {
                    try
                    {
                        CloseOutput(waveOut, buffers);
                    }
                    catch (Exception exception)
                    {
                        Interlocked.Exchange(
                            ref _pendingError,
                            $"Could not close the local voice monitor audio device: {exception}");
                    }
                }

                ClearQueuedFrames();
            }
        }

        private static IntPtr OpenOutput()
        {
            WaveFormat format = new WaveFormat
            {
                FormatTag = 1,
                Channels = 1,
                SamplesPerSecond = SampleRate,
                AverageBytesPerSecond = SampleRate * sizeof(short),
                BlockAlign = sizeof(short),
                BitsPerSample = sizeof(short) * 8,
                ExtraSize = 0
            };

            uint result = waveOutOpen(
                out IntPtr handle,
                WaveMapper,
                ref format,
                IntPtr.Zero,
                IntPtr.Zero,
                0);
            if (result != 0)
            {
                throw new InvalidOperationException(
                    $"Windows waveOutOpen returned error {result}.");
            }

            return handle;
        }

        private static void PrepareBuffers(IntPtr waveOut, OutputBuffer[] buffers)
        {
            int headerSize = Marshal.SizeOf<WaveHeader>();
            int dataSize = MaximumFrameSamples * sizeof(short);

            for (int index = 0; index < buffers.Length; index++)
            {
                IntPtr headerPointer = Marshal.AllocHGlobal(headerSize);
                IntPtr dataPointer;
                try
                {
                    dataPointer = Marshal.AllocHGlobal(dataSize);
                }
                catch
                {
                    Marshal.FreeHGlobal(headerPointer);
                    throw;
                }

                buffers[index] = new OutputBuffer(headerPointer, dataPointer);
                WaveHeader header = new WaveHeader
                {
                    Data = dataPointer,
                    BufferLength = (uint)dataSize
                };
                Marshal.StructureToPtr(header, headerPointer, false);

                uint result = waveOutPrepareHeader(
                    waveOut,
                    headerPointer,
                    (uint)headerSize);
                if (result != 0)
                {
                    throw new InvalidOperationException(
                        $"Windows waveOutPrepareHeader returned error {result}.");
                }

                buffers[index].Prepared = true;
            }
        }

        private static void ReleaseCompletedBuffers(IntPtr waveOut, OutputBuffer[] buffers)
        {
            foreach (OutputBuffer buffer in buffers)
            {
                if (!buffer.InFlight)
                {
                    continue;
                }

                WaveHeader header = Marshal.PtrToStructure<WaveHeader>(buffer.Header);
                if ((header.Flags & WaveHeaderDone) != 0)
                {
                    buffer.InFlight = false;
                }
            }
        }

        private void SubmitQueuedFrames(IntPtr waveOut, OutputBuffer[] buffers)
        {
            foreach (OutputBuffer buffer in buffers)
            {
                if (buffer.InFlight || !_frames.TryDequeue(out short[]? frame))
                {
                    continue;
                }

                Interlocked.Decrement(ref _queuedFrames);
                Marshal.Copy(frame, 0, buffer.Data, frame.Length);
                WaveHeader header = Marshal.PtrToStructure<WaveHeader>(buffer.Header);
                header.BufferLength = (uint)(frame.Length * sizeof(short));
                header.BytesRecorded = 0;
                Marshal.StructureToPtr(header, buffer.Header, false);

                uint result = waveOutWrite(
                    waveOut,
                    buffer.Header,
                    (uint)Marshal.SizeOf<WaveHeader>());
                if (result != 0)
                {
                    throw new InvalidOperationException(
                        $"Windows waveOutWrite returned error {result}.");
                }

                buffer.InFlight = true;
            }
        }

        private static void CloseOutput(IntPtr waveOut, OutputBuffer[] buffers)
        {
            waveOutReset(waveOut);
            int headerSize = Marshal.SizeOf<WaveHeader>();
            Exception? cleanupError = null;
            foreach (OutputBuffer buffer in buffers)
            {
                if (buffer.Header == IntPtr.Zero)
                {
                    continue;
                }

                if (buffer.Prepared)
                {
                    uint result = waveOutUnprepareHeader(waveOut, buffer.Header, (uint)headerSize);
                    if (result != 0)
                    {
                        cleanupError ??= new InvalidOperationException(
                            $"Windows waveOutUnprepareHeader returned error {result}.");
                        continue;
                    }
                }

                Marshal.FreeHGlobal(buffer.Data);
                Marshal.FreeHGlobal(buffer.Header);
                buffer.Data = IntPtr.Zero;
                buffer.Header = IntPtr.Zero;
            }

            uint closeResult = waveOutClose(waveOut);
            if (closeResult != 0)
            {
                cleanupError ??= new InvalidOperationException(
                    $"Windows waveOutClose returned error {closeResult}.");
            }

            if (cleanupError != null)
            {
                throw cleanupError;
            }
        }

        private void ClearQueuedFrames()
        {
            while (_frames.TryDequeue(out _))
            {
            }

            Interlocked.Exchange(ref _queuedFrames, 0);
        }

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct WaveFormat
        {
            public ushort FormatTag;
            public ushort Channels;
            public uint SamplesPerSecond;
            public uint AverageBytesPerSecond;
            public ushort BlockAlign;
            public ushort BitsPerSample;
            public ushort ExtraSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WaveHeader
        {
            public IntPtr Data;
            public uint BufferLength;
            public uint BytesRecorded;
            public UIntPtr User;
            public uint Flags;
            public uint Loops;
            public IntPtr Next;
            public UIntPtr Reserved;
        }

        private sealed class OutputBuffer
        {
            public OutputBuffer(IntPtr header, IntPtr data)
            {
                Header = header;
                Data = data;
            }

            public IntPtr Header;
            public IntPtr Data;
            public bool Prepared;
            public bool InFlight;
        }

        [DllImport("winmm.dll", EntryPoint = "waveOutOpen")]
        private static extern uint waveOutOpen(
            out IntPtr waveOut,
            uint deviceId,
            ref WaveFormat format,
            IntPtr callback,
            IntPtr instance,
            uint flags);

        [DllImport("winmm.dll", EntryPoint = "waveOutPrepareHeader")]
        private static extern uint waveOutPrepareHeader(
            IntPtr waveOut,
            IntPtr header,
            uint headerSize);

        [DllImport("winmm.dll", EntryPoint = "waveOutUnprepareHeader")]
        private static extern uint waveOutUnprepareHeader(
            IntPtr waveOut,
            IntPtr header,
            uint headerSize);

        [DllImport("winmm.dll", EntryPoint = "waveOutWrite")]
        private static extern uint waveOutWrite(
            IntPtr waveOut,
            IntPtr header,
            uint headerSize);

        [DllImport("winmm.dll", EntryPoint = "waveOutReset")]
        private static extern uint waveOutReset(IntPtr waveOut);

        [DllImport("winmm.dll", EntryPoint = "waveOutClose")]
        private static extern uint waveOutClose(IntPtr waveOut);
    }
}
