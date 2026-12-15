using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NVorbis;

namespace KristalLauncher
{
    internal static class MusicAudio
    {
        private const int PcmLimit = 256 * 1024 * 1024;
        private static readonly HashSet<string> Embedded = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "NVorbis", "System.Memory", "System.Buffers", "System.Runtime.CompilerServices.Unsafe", "System.Numerics.Vectors", "System.ValueTuple"
        };

        static MusicAudio()
        {
            AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        }

        internal static Task<string> Prepare(string path, CancellationToken cancel)
        {
            if (!Path.GetExtension(path).Equals(".ogg", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(path);
            return Task.Run(() => DecodeVorbis(path, cancel), cancel);
        }

        private static string DecodeVorbis(string path, CancellationToken cancel)
        {
            string temporary = Path.Combine(Path.GetTempPath(), "Kristal-music-" + Guid.NewGuid().ToString("N") + ".wav");
            try
            {
                using (var vorbis = new VorbisReader(path))
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new BinaryWriter(file, Encoding.ASCII))
                {
                    int channels = vorbis.Channels;
                    int rate = vorbis.SampleRate;
                    if (channels < 1 || channels > 2 || rate < 8000 || rate > 192000)
                        throw new InvalidDataException("Unsupported Vorbis stream format.");

                    WriteWaveHeader(writer, channels, rate, 0);
                    var samples = new float[8192];
                    var pcm = new byte[samples.Length * 2];
                    int bytes = 0;
                    int count;
                    while ((count = vorbis.ReadSamples(samples, 0, samples.Length)) > 0)
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (bytes + count * 2 > PcmLimit)
                            throw new InvalidDataException("Vorbis stream exceeds the playback size limit.");
                        for (int i = 0; i < count; i++)
                        {
                            int sample = (int)(Math.Max(-1f, Math.Min(1f, samples[i])) * short.MaxValue);
                            pcm[i * 2] = (byte)sample;
                            pcm[i * 2 + 1] = (byte)(sample >> 8);
                        }
                        writer.Write(pcm, 0, count * 2);
                        bytes += count * 2;
                    }
                    cancel.ThrowIfCancellationRequested();
                    if (bytes == 0)
                        throw new InvalidDataException("Empty Vorbis stream.");
                    file.Position = 0;
                    WriteWaveHeader(writer, channels, rate, bytes);
                }
                return temporary;
            }
            catch
            {
                RemoveTemporary(temporary);
                throw;
            }
        }

        private static void WriteWaveHeader(BinaryWriter writer, int channels, int rate, int bytes)
        {
            writer.Write(0x46464952);
            writer.Write(36 + bytes);
            writer.Write(0x45564157);
            writer.Write(0x20746d66);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)channels);
            writer.Write(rate);
            writer.Write(rate * channels * 2);
            writer.Write((short)(channels * 2));
            writer.Write((short)16);
            writer.Write(0x61746164);
            writer.Write(bytes);
        }

        internal static void RemoveTemporary(string path)
        {
            if (path == null)
                return;
            try { File.Delete(path); }
            catch (IOException) { Task.Run(() => RetryDelete(path)); }
            catch (UnauthorizedAccessException) { }
        }

        private static async Task RetryDelete(string path)
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                await Task.Delay(250).ConfigureAwait(false);
                try { File.Delete(path); return; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { return; }
            }
        }

        private static Assembly Resolve(object sender, ResolveEventArgs args)
        {
            string name = new AssemblyName(args.Name).Name;
            if (!Embedded.Contains(name))
                return null;

            using (Stream resource = typeof(MusicAudio).Assembly.GetManifestResourceStream("music." + name + ".dll"))
            {
                if (resource == null)
                    return null;
                using (var memory = new MemoryStream())
                {
                    resource.CopyTo(memory);
                    return Assembly.Load(memory.ToArray());
                }
            }
        }
    }
}
