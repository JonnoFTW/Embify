using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using MathNet.Numerics.IntegralTransforms;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

internal sealed class Encoder : IDisposable
{
    private readonly InferenceSession session;
    private static readonly (int Bin, double Weight)[][] Filters = MakeFilters();
    private static readonly double[] Window = Enumerable.Range(0, 1024)
        .Select(i => 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / 1024)).ToArray();

    public Encoder()
    {
        var providers = OrtEnv.Instance().GetAvailableProviders();
        using var options = new SessionOptions { IntraOpNumThreads = 2 };
        string provider = "CPU";
        try
        {
            if (providers.Contains("CUDAExecutionProvider"))
            {
                provider = "CUDA";
                options.AppendExecutionProvider_CUDA();
            }
            else if (providers.Contains("DmlExecutionProvider"))
            {
                options.EnableMemoryPattern = false;
                options.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
                provider = "DirectML";
                options.AppendExecutionProvider_DML();
            }
            session = new InferenceSession("audio_model.onnx", options);
            Console.Error.WriteLine($"CLAP session initialized with {provider}.");
        }
        catch (Exception ex) when (provider != "CPU" && ex is (OnnxRuntimeException or DllNotFoundException or EntryPointNotFoundException))
        {
            Console.Error.WriteLine($"{provider} session failed ({ex.Message}). Retrying on CPU.");
            using var cpu = new SessionOptions { IntraOpNumThreads = 2 };
            session = new InferenceSession("audio_model.onnx", cpu);
        }
    }

    public float[] Encode(Track track)
    {
        var start = Math.Max(0, track.Seconds / 2 - 5);
        const string embyLinuxDecoder = "/opt/emby-server/bin/emby-ffmpeg";
        string decoder = Environment.GetEnvironmentVariable("EMBIFY_FFMPEG") ??
            (File.Exists(embyLinuxDecoder) ? embyLinuxDecoder : "ffmpeg");
        var args = new ProcessStartInfo(decoder)
        {
            UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
        };
        foreach (var arg in new[] { "-nostdin", "-v", "error", "-ss", start.ToString("F3", CultureInfo.InvariantCulture),
            "-i", track.Path, "-map", "0:a:0", "-t", "10", "-ac", "1", "-ar", "48000", "-f", "f32le", "pipe:1" })
            args.ArgumentList.Add(arg);
        using var process = Process.Start(args) ?? throw new IOException("Cannot start FFmpeg.");
        using var bytes = new MemoryStream();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try { process.StandardOutput.BaseStream.CopyToAsync(bytes, timeout.Token).GetAwaiter().GetResult();
            process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult(); }
        finally { if (!process.HasExited) process.Kill(true); }
        var count = checked((int)bytes.Length / sizeof(float));
        if (process.ExitCode != 0 || count == 0 || count > 480000) throw new InvalidDataException("Audio decode failed.");
        var pcm = new float[480000];
        Buffer.BlockCopy(bytes.GetBuffer(), 0, pcm, 0, count * sizeof(float));
        for (var offset = count; offset + count <= pcm.Length; offset += count)
            Array.Copy(pcm, 0, pcm, offset, count);
        using var result = session.Run(new[] { NamedOnnxValue.CreateFromTensor("input_features", Features(pcm)) });
        var vector = result.Single(x => x.Name == "audio_embeds").AsTensor<float>().ToArray();
        var norm = Math.Sqrt(vector.Sum(x => (double)x * x));
        if (vector.Length != 512 || !double.IsFinite(norm) || norm == 0)
            throw new InvalidDataException("Invalid CLAP embedding.");
        return vector.Select(x => (float)(x / norm)).ToArray();
    }

    private static DenseTensor<float> Features(float[] pcm)
    {
        var output = new DenseTensor<float>(new[] { 1, 1, 1001, 64 });
        var frame = new Complex[1024];
        var power = new double[513];
        for (int t = 0; t <= 1000; t++)
        {
            for (int i = 0; i < frame.Length; i++)
            {
                var index = Math.Abs(t * 480 + i - 512);
                if (index >= pcm.Length) index = 2 * pcm.Length - 2 - index;
                frame[i] = Window[i] * pcm[index];
            }
            Fourier.Forward(frame, FourierOptions.NoScaling);
            for (int i = 0; i < power.Length; i++)
                power[i] = frame[i].Real * frame[i].Real + frame[i].Imaginary * frame[i].Imaginary;
            for (int m = 0; m < Filters.Length; m++)
            {
                double sum = 0;
                foreach (var (bin, weight) in Filters[m]) sum += power[bin] * weight;
                output[0, 0, t, m] = (float)(10 * Math.Log10(Math.Max(1e-10, sum)));
            }
        }
        return output;
    }

    private static (int, double)[][] MakeFilters()
    {
        double step = Math.Log(6.4) / 27;
        double Mel(double hz) => hz < 1000 ? hz * 0.015 : 15 + Math.Log(hz / 1000) / step;
        double Hz(double mel) => mel < 15 ? mel / 0.015 : 1000 * Math.Exp(step * (mel - 15));
        var edges = Enumerable.Range(0, 66).Select(i => Hz(Mel(50) + (Mel(14000) - Mel(50)) * i / 65)).ToArray();
        return Enumerable.Range(0, 64).Select(m =>
        {
            var bins = new List<(int, double)>();
            for (int b = 0; b <= 512; b++)
            {
                double hz = b * 48000d / 1024;
                double value = Math.Min((hz - edges[m]) / (edges[m+1] - edges[m]),
                    (edges[m+2] - hz) / (edges[m+2] - edges[m+1]));
                if (value > 0) bins.Add((b, 2 * value / (edges[m+2] - edges[m])));
            }
            return bins.ToArray();
        }).ToArray();
    }
    public void Dispose() => session.Dispose();
}
