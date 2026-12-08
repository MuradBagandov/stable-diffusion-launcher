using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

internal sealed class GenerationReading
{
    internal readonly string Text;
    internal readonly string Summary;
    internal readonly double Fraction;
    internal readonly bool? Busy;
    internal readonly string RunId;
    internal readonly string Details;

    internal GenerationReading(string text, double fraction = 0, string summary = null, bool? busy = null, string runId = null, string details = null)
    {
        Text = text;
        Fraction = fraction;
        Summary = summary ?? text;
        Busy = busy;
        RunId = string.IsNullOrEmpty(runId) ? null : runId;
        Details = details;
    }
}

internal sealed class WebUiSession
{
    private readonly List<ArgumentToken> arguments;
    private readonly string directory;
    internal bool ApiEnabled { get; }

    internal WebUiSession(string batchPath, string args)
    {
        directory = Path.GetDirectoryName(Path.GetFullPath(batchPath));
        arguments = ArgumentText.Parse(args ?? "");
        ApiEnabled = Find("--api", 'f') != null || Find("--nowebui", 'f') != null;
    }

    internal OptionOccurrence Find(string name, char kind)
    {
        return ArgumentText.Find(arguments, new ArgumentOption { Name = name, Names = new[] { name }, Kind = kind }).LastOrDefault();
    }

    internal string Value(string name)
    {
        return Find(name, 't')?.Values.LastOrDefault();
    }

    internal void Submit(Uri address, int port, GenerationRequest job, CancellationToken cancellation)
    {
        string body = new JavaScriptSerializer().Serialize(new
        {
            prompt = job.Prompt, negative_prompt = job.NegativePrompt, seed = job.Seed,
            width = job.Width, height = job.Height, steps = job.Steps, cfg_scale = job.Cfg,
            sampler_name = "Euler", batch_size = 1, n_iter = 1,
            send_images = false, save_images = false
        });
        Request(address, port, "txt2img", body, 7200000, cancellation, null);
    }

    internal void Interrupt(Uri address, int port)
    {
        Request(address, port, "interrupt", "{}", 8000, CancellationToken.None, null);
    }

    internal string Checkpoint(Uri address, int port, CancellationToken cancellation)
    {
        string model = null;
        Request(address, port, "options", null, 10000, cancellation, stream =>
        {
            const int limit = 1024 * 1024;
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                var buffer = new char[limit + 1];
                int count = reader.ReadBlock(buffer, 0, buffer.Length);
                if (count > limit) throw new InvalidDataException("WebUI вернул слишком большой список настроек.");
                var settings = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(new string(buffer, 0, count));
                model = Setting(settings, "sd_model_checkpoint");
            }
        });
        if (string.IsNullOrWhiteSpace(model)) throw new InvalidOperationException("WebUI не сообщил имя загруженной модели.");
        return model;
    }

    internal CustomizationChoices ReadCustomizationChoices(Uri address, int port)
    {
        var choices = new CustomizationChoices();
        var config = new UriBuilder(address) { Path = address.AbsolutePath.TrimEnd('/') + "/config", Query = "", Fragment = "" };
        string credentials = address.Port == port ? Value("--gradio-auth")?.Split(',').FirstOrDefault() : null;
        object ui = ChoiceResponse(read => Send(config.Uri, credentials, null, 2200, CancellationToken.None, read));
        if (ui == null && config.Path != "/config")
        {
            config.Path = "/config";
            ui = ChoiceResponse(read => Send(config.Uri, credentials, null, 2200, CancellationToken.None, read));
        }
        choices.ReadUi(ui as Dictionary<string, object>);
        if (ApiEnabled)
        {
            if (!choices.Has(CustomizationChoiceKind.Sampler)) choices.ReadApi(CustomizationChoiceKind.Sampler,
                ChoiceResponse(read => Request(address, port, "samplers", null, 2200, CancellationToken.None, read)));
            if (!choices.Has(CustomizationChoiceKind.Scheduler)) choices.ReadApi(CustomizationChoiceKind.Scheduler,
                ChoiceResponse(read => Request(address, port, "schedulers", null, 2200, CancellationToken.None, read)));
        }
        return choices;
    }

    internal Dictionary<string, object> ReadAdvisorOptions(Uri address, int port)
    {
        return ChoiceResponse(read => Request(address, port, "options", null, 2200, CancellationToken.None, read)) as Dictionary<string, object>;
    }

    private static object ChoiceResponse(Action<Action<Stream>> request)
    {
        object result = null;
        try
        {
            request(stream =>
            {
                const int limit = 4 * 1024 * 1024;
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    var buffer = new char[limit + 1];
                    int count = reader.ReadBlock(buffer, 0, buffer.Length);
                    if (count <= limit)
                        result = new JavaScriptSerializer { MaxJsonLength = limit }.DeserializeObject(new string(buffer, 0, count));
                }
            });
        }
        catch (WebException exception) { exception.Response?.Dispose(); }
        catch (Exception exception) when (exception is IOException || exception is ArgumentException || exception is InvalidOperationException) { }
        return result;
    }

    private void Request(Uri address, int port, string route, string body, int timeout, CancellationToken cancellation, Action<Stream> read)
    {
        if (address == null || !ApiEnabled) throw new InvalidOperationException("Нужен готовый сеанс с включённым --api.");
        string credentials = address.Port == port ? Value("--api-auth")?.Split(',').FirstOrDefault() : null;
        var endpoint = new UriBuilder(address) { Path = address.AbsolutePath.TrimEnd('/') + "/sdapi/v1/" + route, Query = "", Fragment = "" };
        try
        {
            try { Send(endpoint.Uri, credentials, body, timeout, cancellation, read); }
            catch (WebException exception) when (address.AbsolutePath != "/" && ErrorStatus(exception) == HttpStatusCode.NotFound)
            {
                exception.Response?.Dispose();
                endpoint.Path = "/sdapi/v1/" + route;
                Send(endpoint.Uri, credentials, body, timeout, cancellation, read);
            }
        }
        catch (WebException exception) when (ErrorStatus(exception) == HttpStatusCode.NotFound)
        {
            exception.Response?.Dispose();
            throw new InvalidOperationException("WebUI не предоставил метод API " + route + ". Проверьте --api.", exception);
        }
    }

    private static HttpStatusCode? ErrorStatus(WebException exception)
    {
        return (exception.Response as HttpWebResponse)?.StatusCode;
    }

    private static void Send(Uri endpoint, string credentials, string body, int timeout, CancellationToken cancellation, Action<Stream> read)
    {
        cancellation.ThrowIfCancellationRequested();
        var request = CreateRequest(endpoint, credentials, timeout);
        byte[] data = body == null ? null : Encoding.UTF8.GetBytes(body);
        if (data != null)
        {
            request.Method = "POST";
            request.ContentType = "application/json";
            request.ContentLength = data.Length;
        }
        using (cancellation.Register(request.Abort))
        {
            try
            {
                if (data != null)
                    using (var stream = request.GetRequestStream()) stream.Write(data, 0, data.Length);
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    if ((int)response.StatusCode < 200 || (int)response.StatusCode >= 300 ||
                        !response.ContentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("WebUI не вернул ответ API в формате JSON.");
                    if (read != null) using (Stream stream = response.GetResponseStream()) read(stream);
                }
            }
            catch (WebException exception)
            {
                if (cancellation.IsCancellationRequested)
                {
                    exception.Response?.Dispose();
                    throw new OperationCanceledException(cancellation);
                }
                if (ErrorStatus(exception) == HttpStatusCode.NotFound) throw;
                HttpStatusCode? status = Status(exception);
                if (status == HttpStatusCode.Unauthorized || status == HttpStatusCode.Forbidden)
                    throw new InvalidOperationException("WebUI отклонил авторизацию API.", exception);
                if (status.HasValue) throw new InvalidOperationException("API WebUI вернул HTTP " + (int)status.Value + ".", exception);
                throw;
            }
        }
    }

    internal GenerationReading ReadGeneration(Uri address, int sessionPort)
    {
        try
        {
            var endpoint = new UriBuilder(address)
            {
                Path = address.AbsolutePath.TrimEnd('/') + "/sdapi/v1/progress",
                Query = "skip_current_image=true", Fragment = ""
            };
            string credentials = address.Port == sessionPort ? Value("--api-auth")?.Split(',').FirstOrDefault() : null;
            ProgressResponse progress;
            try { progress = ReadProgress(endpoint.Uri, credentials); }
            catch (WebException exception) when (address.AbsolutePath != "/" && Status(exception) == HttpStatusCode.NotFound)
            {
                endpoint.Path = "/sdapi/v1/progress";
                progress = ReadProgress(endpoint.Uri, credentials);
            }
            if (progress?.progress == null || double.IsNaN(progress.progress.Value) || double.IsInfinity(progress.progress.Value))
                return new GenerationReading("API недоступен");
            int? jobs = progress.state?.job_count;
            string runId = progress.state?.job_timestamp;
            if (progress.progress <= 0 && jobs.GetValueOrDefault() == 0 && string.IsNullOrEmpty(progress.state?.job))
                return jobs.HasValue ? new GenerationReading("Ожидание генерации", summary: "Ожидание", busy: false) :
                    new GenerationReading("Состояние генерации недоступно");
            double fraction = Math.Max(0, Math.Min(1, progress.progress.Value));
            string percent = Math.Round(fraction * 100).ToString(CultureInfo.CurrentCulture) + "%";
            var details = new List<string>(3);
            ProgressState state = progress.state;
            if (state?.sampling_step >= 0 && state.sampling_steps > 0 && state.sampling_step <= state.sampling_steps)
                details.Add("Шаг " + state.sampling_step + "/" + state.sampling_steps);
            if (jobs > 1 && state.job_no >= 0 && state.job_no < jobs)
                details.Add("Этап " + (state.job_no.Value + 1) + "/" + jobs);
            double seconds = progress.eta_relative.GetValueOrDefault();
            string text = percent, summary = percent;
            if (seconds > 0 && seconds < TimeSpan.FromDays(7).TotalSeconds)
            {
                var remaining = TimeSpan.FromSeconds(Math.Ceiling(seconds));
                string eta = remaining.TotalHours >= 1
                    ? (int)remaining.TotalHours + ":" + remaining.ToString(@"mm\:ss", CultureInfo.InvariantCulture)
                    : remaining.ToString(@"m\:ss", CultureInfo.InvariantCulture);
                text += "  ·  осталось ≈ " + eta;
                summary += "  ·  " + eta;
                details.Add("≈ " + eta);
            }
            return new GenerationReading(text, fraction, summary, true, runId, string.Join(" · ", details));
        }
        catch (WebException exception)
        {
            HttpStatusCode? code = Status(exception);
            if (code == HttpStatusCode.Unauthorized || code == HttpStatusCode.Forbidden)
                return new GenerationReading("Доступ к API закрыт", summary: "Нет доступа");
            return new GenerationReading("API недоступен");
        }
        catch (Exception exception) when (exception is IOException || exception is InvalidOperationException || exception is ArgumentException)
        {
            return new GenerationReading("API недоступен");
        }
    }

    private static HttpStatusCode? Status(WebException exception)
    {
        using (var response = exception.Response as HttpWebResponse) return response?.StatusCode;
    }

    private static ProgressResponse ReadProgress(Uri endpoint, string credentials)
    {
        const int limit = 64 * 1024;
        var request = CreateRequest(endpoint, credentials, 1400);
        using (var response = (HttpWebResponse)request.GetResponse())
        using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
        {
            var content = new char[limit + 1];
            int count = reader.ReadBlock(content, 0, content.Length);
            if (count > limit) return null;
            return new JavaScriptSerializer { MaxJsonLength = limit }.Deserialize<ProgressResponse>(new string(content, 0, count));
        }
    }

    private static HttpWebRequest CreateRequest(Uri endpoint, string credentials, int timeout)
    {
        var request = (HttpWebRequest)WebRequest.Create(endpoint);
        request.Proxy = null;
        request.AllowAutoRedirect = false;
        request.Timeout = timeout;
        request.ReadWriteTimeout = Math.Min(timeout, 8000);
        request.Accept = "application/json";
        if (request.ServicePoint.ConnectionLimit < 4) request.ServicePoint.ConnectionLimit = 4;
        if (!string.IsNullOrEmpty(credentials) && credentials.Contains(":"))
            request.Headers[HttpRequestHeader.Authorization] = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials.Trim()));
        return request;
    }

    private sealed class ProgressResponse
    {
        public double? progress { get; set; }
        public double? eta_relative { get; set; }
        public ProgressState state { get; set; }
    }

    private sealed class ProgressState
    {
        public int? job_count { get; set; }
        public int? job_no { get; set; }
        public int? sampling_step { get; set; }
        public int? sampling_steps { get; set; }
        public string job { get; set; }
        public string job_timestamp { get; set; }
    }

    internal string ResultsDirectory(string kind)
    {
        return ResultsDirectory(kind, ReadSettings());
    }

    internal Dictionary<string, object> ReadSettings()
    {
        string config = CustomizationPath(true);
        return File.Exists(config) ? LaunchSettings.ReadJson<Dictionary<string, object>>(config) : null;
    }

    internal string ResultsDirectory(string kind, Dictionary<string, object> settings)
    {
        string output = Path.Combine(DataDirectory, "outputs");
        string shared = Setting(settings, "outdir_samples");
        if (!string.IsNullOrWhiteSpace(shared)) return Resolve(shared, output);

        string selected = Setting(settings, "outdir_" + kind + "_samples");
        return Resolve(selected, Path.Combine(output, kind + "-images"));
    }

    internal string CustomizationPath(bool appearance)
    {
        return appearance
            ? Resolve(Value("--ui-settings-file"), Path.Combine(DataDirectory, "config.json"))
            : Resolve(Value("--ui-config-file"), Path.Combine(DataDirectory, "ui-config.json"));
    }

    internal string DataDirectory { get { return Resolve(Value("--data-dir"), directory); } }

    internal string Resolve(string value, string fallback)
    {
        return string.IsNullOrWhiteSpace(value) ? fallback : Path.GetFullPath(Path.Combine(directory, value));
    }

    private static string Setting(Dictionary<string, object> settings, string key)
    {
        object item;
        return settings != null && settings.TryGetValue(key, out item) ? item as string : null;
    }
}

internal enum CustomizationChoiceKind { None, Sampler, Scheduler }

internal sealed class CustomizationChoices
{
    private readonly Dictionary<int, string[]> lists = new Dictionary<int, string[]>();
    internal bool Available { get { return lists.Count > 0; } }

    private static int Key(CustomizationChoiceKind kind, int section) { return (int)kind * 10 + section + 1; }
    internal static CustomizationChoiceKind Kind(string name)
    {
        if (name == "Sampler" || name == "Sampling method") return CustomizationChoiceKind.Sampler;
        return name == "Schedule type" || name == "Scheduler" ? CustomizationChoiceKind.Scheduler : CustomizationChoiceKind.None;
    }

    internal string[] For(CustomizationEntry entry)
    {
        CustomizationChoiceKind kind = Kind(entry.Name);
        if (!entry.Fields.Contains("value") || kind == CustomizationChoiceKind.None || entry.Section >= 2) return Array.Empty<string>();
        return lists.TryGetValue(Key(kind, entry.Section), out string[] result) || lists.TryGetValue(Key(kind, -1), out result)
            ? result : Array.Empty<string>();
    }

    internal bool Has(CustomizationChoiceKind kind)
    {
        return lists.ContainsKey(Key(kind, -1)) || lists.ContainsKey(Key(kind, 0)) && lists.ContainsKey(Key(kind, 1));
    }

    private static object Get(Dictionary<string, object> data, string key)
    {
        return data != null && data.TryGetValue(key, out object value) ? value : null;
    }

    private static IEnumerable<object> Items(object value)
    {
        return value is IList list ? list.Cast<object>() : Enumerable.Empty<object>();
    }

    internal void ReadUi(Dictionary<string, object> config)
    {
        foreach (var component in Items(Get(config, "components")).OfType<Dictionary<string, object>>())
        {
            var props = Get(component, "props") as Dictionary<string, object>;
            string label = Get(props, "label") as string;
            string id = Get(props, "elem_id") as string ?? "";
            CustomizationChoiceKind kind = Kind(label);
            if (kind == CustomizationChoiceKind.None) continue;
            var items = Items(Get(props, "choices")).Select(item => item as string ?? Items(item).LastOrDefault() as string);
            int section = id.StartsWith("txt2img", StringComparison.Ordinal) ? 0 : id.StartsWith("img2img", StringComparison.Ordinal) ? 1 : -1;
            Store(kind, section, items);
        }
    }

    internal void ReadApi(CustomizationChoiceKind kind, object response)
    {
        Store(kind, -1, Items(response).OfType<Dictionary<string, object>>().Select(item =>
            (kind == CustomizationChoiceKind.Scheduler ? Get(item, "label") as string : null) ?? Get(item, "name") as string));
    }

    private void Store(CustomizationChoiceKind kind, int section, IEnumerable<string> values)
    {
        string[] labels = values.Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.Ordinal).ToArray();
        int key = Key(kind, section);
        if (labels.Length != 0 && !lists.ContainsKey(key)) lists.Add(key, labels);
    }
}
