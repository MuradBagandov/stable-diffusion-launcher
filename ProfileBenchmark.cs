using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

internal static class ProfileBenchmark
{
    private sealed class Result
    {
        internal string Model;
        internal TimeSpan Elapsed;
        internal double? Peak;
    }

    internal static async Task<string> Run(StartupProfile first, StartupProfile second, GenerationRequest request,
        CancellationToken cancellation, Action<string> progress, Func<StartupProfile, LaunchSession> start,
        Func<LaunchSession, Task> stop)
    {
        Result baseline = await Measure(first, null, request, cancellation, progress, start, stop);
        Result comparison = await Measure(second, baseline.Model, request, cancellation,
            stage => progress(Format(first.Name, baseline) + "\r\n\r\n" + stage), start, stop);
        return "Модель  " + baseline.Model + "\r\n" +
            request.Width + " × " + request.Height + "  ·  seed " + request.Seed + "  ·  " + request.Steps + " шагов  ·  Euler\r\n\r\n" +
            Format(first.Name, baseline) + "\r\n" + Format(second.Name, comparison);
    }

    private static async Task<Result> Measure(StartupProfile profile, string expectedModel, GenerationRequest request,
        CancellationToken cancellation, Action<string> progress, Func<StartupProfile, LaunchSession> start, Func<LaunchSession, Task> stop)
    {
        cancellation.ThrowIfCancellationRequested();
        progress("Запуск временного сеанса «" + profile.Name + "»…");
        LaunchSession session = start(profile);
        try
        {
            DateTime deadline = DateTime.UtcNow.AddMinutes(5);
            while (!session.CanGenerate)
            {
                if (!session.IsActive) throw new InvalidOperationException(session.LastFailure ?? session.Status);
                if (DateTime.UtcNow >= deadline) throw new TimeoutException("WebUI не стал доступен за пять минут.");
                await Task.Delay(200, cancellation);
            }

            string model = await session.ReadCheckpoint(cancellation);
            if (expectedModel != null && !string.Equals(model, expectedModel, StringComparison.Ordinal))
                throw new InvalidOperationException("Профили используют разные модели. Выберите одну модель для обоих профилей.\r\n" +
                    expectedModel + "\r\n" + model);

            progress("Измерение генерации · " + profile.Name + "\r\nМодель  " + model);
            var result = new Result { Model = model };
            var target = new[] { new ResourceTarget(session) };
            using (var sampler = new SessionResources())
            {
                var stopwatch = Stopwatch.StartNew();
                Task generation = session.SubmitGeneration(request, cancellation);
                Task<TimeSpan> elapsed = generation.ContinueWith(task => stopwatch.Elapsed, CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                while (!generation.IsCompleted)
                {
                    double? sample = await Task.Run(() => sampler.Sample(target).FirstOrDefault()?.Vram);
                    if (sample.HasValue && (!result.Peak.HasValue || result.Peak < sample)) result.Peak = sample;
                    await Task.WhenAny(generation, Task.Delay(380));
                }
                await generation;
                result.Elapsed = await elapsed;
            }
            return result;
        }
        finally { await stop(session); }
    }

    private static string Format(string profile, Result result)
    {
        string peak = result.Peak.HasValue ? (result.Peak.Value / (1024d * 1024)).ToString("0", CultureInfo.CurrentCulture) + " МБ" : "недоступен";
        return profile + "  ·  " + result.Elapsed.TotalSeconds.ToString("0.00", CultureInfo.CurrentCulture) + " с  ·  Пик VRAM " + peak;
    }
}
