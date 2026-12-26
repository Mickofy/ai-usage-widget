using System.Media;

namespace CodexUsageWidget;

internal static class ResetAlertSound
{
    private static readonly Lazy<byte[]> ChimeWav = new(BuildChimeWav);

    public static void Play()
    {
        _ = Task.Run(() =>
        {
            try
            {
                using var stream = new MemoryStream(ChimeWav.Value, writable: false);
                using var player = new SoundPlayer(stream);
                player.PlaySync();
            }
            catch (Exception ex)
            {
                AppLog.Write("Could not play custom reset alert chime", ex);
                try
                {
                    SystemSounds.Asterisk.Play();
                }
                catch
                {
                    // Ignore audio failures on headless or muted systems.
                }
            }
        });
    }

    private static byte[] BuildChimeWav()
    {
        const int sampleRate = 24_000;
        const short bitsPerSample = 16;
        const short channels = 1;

        // Soft ascending three-note chime (C6 -> E6 -> G6).
        (double Freq, double StartSec, double DurationSec, double Gain)[] notes =
        {
            (1046.50, 0.00, 0.24, 0.22),
            (1318.51, 0.12, 0.28, 0.20),
            (1567.98, 0.25, 0.42, 0.22)
        };

        double totalSec = 0.72;
        int sampleCount = (int)(sampleRate * totalSec);
        int dataSize = sampleCount * channels * (bitsPerSample / 8);

        using var ms = new MemoryStream(44 + dataSize);
        using var writer = new BinaryWriter(ms);

        // RIFF header
        writer.Write("RIFF"u8);
        writer.Write(36 + dataSize);
        writer.Write("WAVE"u8);

        // fmt chunk
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1); // PCM
        writer.Write(channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * channels * (bitsPerSample / 8));
        writer.Write((short)(channels * (bitsPerSample / 8)));
        writer.Write(bitsPerSample);

        // data chunk
        writer.Write("data"u8);
        writer.Write(dataSize);

        for (int i = 0; i < sampleCount; i++)
        {
            double t = (double)i / sampleRate;
            double value = 0d;

            foreach (var (freq, start, duration, gain) in notes)
            {
                double local = t - start;
                if (local < 0d || local > duration)
                    continue;

                double attack = Math.Min(1d, local / 0.012d);
                double decay = Math.Exp(-local * 5.2d / duration);
                double envelope = attack * decay;

                double tone = Math.Sin(2d * Math.PI * freq * local)
                    + 0.15d * Math.Sin(2d * Math.PI * freq * 2d * local);
                value += tone * gain * envelope;
            }

            double clamped = Math.Clamp(value, -0.95d, 0.95d);
            short sample = (short)(clamped * short.MaxValue);
            writer.Write(sample);
        }

        return ms.ToArray();
    }
}
