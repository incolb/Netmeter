using System.IO;
using System.Media;

namespace TrafficMonitor.Services;

public enum SoundCue { Info, Success, Warning, Alert }

/// <summary>#35 Minimalist tovushli signallar (Soundscape): tashqi .wav faylsiz sof sintez.</summary>
public static class SoundscapeService
{
    public static void Play(SoundCue cue, bool enabled)
    {
        if (!enabled) return;
        Task.Run(() =>
        {
            try
            {
                (double f1, double f2, int ms) = cue switch
                {
                    SoundCue.Success => (587.3, 880.0, 140),   // D5 -> A5
                    SoundCue.Warning => (440.0, 349.2, 170),   // A4 -> F4
                    SoundCue.Alert => (523.3, 311.1, 210),     // C5 -> Eb4
                    _ => (659.3, 784.0, 120)                   // E5 -> G5
                };
                byte[] wav = SynthesizeTwoToneWav(f1, f2, ms);
                using var msStream = new MemoryStream(wav);
                using var player = new SoundPlayer(msStream);
                player.PlaySync();
            }
            catch { }
        });
    }

    private static byte[] SynthesizeTwoToneWav(double freq1, double freq2, int toneMs)
    {
        const int sampleRate = 22050;
        int samplesPerTone = sampleRate * toneMs / 1000;
        int totalSamples = samplesPerTone * 2;
        byte[] pcm = new byte[totalSamples * 2];

        for (int i = 0; i < totalSamples; i++)
        {
            bool second = i >= samplesPerTone;
            int local = second ? i - samplesPerTone : i;
            double t = (double)local / sampleRate;
            double dur = (double)samplesPerTone / sampleRate;
            double env = Math.Sin(Math.PI * Math.Clamp(t / dur, 0, 1));
            double f = second ? freq2 : freq1;
            short val = (short)(Math.Sin(2 * Math.PI * f * t) * env * 5200);
            pcm[i * 2] = (byte)(val & 0xFF);
            pcm[i * 2 + 1] = (byte)((val >> 8) & 0xFF);
        }

        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write("RIFF".ToCharArray());
        bw.Write(36 + pcm.Length);
        bw.Write("WAVEfmt ".ToCharArray());
        bw.Write(16);
        bw.Write((short)1);
        bw.Write((short)1);
        bw.Write(sampleRate);
        bw.Write(sampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write("data".ToCharArray());
        bw.Write(pcm.Length);
        bw.Write(pcm);
        return ms.ToArray();
    }
}
