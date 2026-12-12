using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace KoeType.Desktop
{
    internal enum ResultStatus
    {
        Pending,
        Inserted,
        NotInserted,
        Unconfirmed,
        PartlyInserted,
        PartialRecognition,
    }

    internal sealed class DictationResult
    {
        public DictationResult(string text, ResultStatus status = ResultStatus.Pending, string? note = null, string? model = null)
            : this(text, DateTime.Now, status, note, model)
        {
        }

        public DictationResult(string text, DateTime time, ResultStatus status, string? note, string? model = null)
        {
            Text = text;
            Time = time;
            Status = status;
            Note = note;
            Model = model;
        }

        public string Text { get; set; }

        public DateTime Time { get; }

        public ResultStatus Status { get; set; }

        /// <summary>KoeType's own note in its source (Japanese) form; show it through <see cref="DisplayNote"/>.</summary>
        public string? Note { get; set; }

        /// <summary>The speech model that transcribed this result: "cohere" or "whisper"; null when nothing was transcribed.</summary>
        public string? Model { get; set; }

        /// <summary>The note in the current UI language, re-rendered on every read so a language switch applies to old results.</summary>
        public string DisplayNote => UiLanguage.Message(Note);

        public string StatusLabel
        {
            get
            {
                switch (Status)
                {
                    case ResultStatus.Inserted: return UiLanguage.Text("desktop.result.typed", "入力済み", "Typed");
                    case ResultStatus.NotInserted: return UiLanguage.Text("desktop.result.notTyped", "未入力", "Not typed");
                    case ResultStatus.Unconfirmed: return UiLanguage.Text("desktop.result.checkTarget", "入力先を要確認", "Check target");
                    case ResultStatus.PartlyInserted: return UiLanguage.Text("desktop.result.partlyTyped", "途中まで入力", "Partly typed");
                    case ResultStatus.PartialRecognition: return UiLanguage.Text("desktop.result.partialNotTyped", "一部のみ・未入力", "Partial, not typed");
                    default: return UiLanguage.Text("desktop.result.processing", "処理中", "Processing");
                }
            }
        }

        public override string ToString()
        {
            string oneLine = Text.Replace('\r', ' ').Replace('\n', ' ');
            if (oneLine.Length > 48)
            {
                oneLine = oneLine.Substring(0, 47) + "…";
            }

            return Time.ToString("HH:mm") + "  [" + StatusLabel + "]  " + oneLine;
        }
    }

    /// <summary>Recent results, kept in memory only and lost when KoeType exits.</summary>
    internal sealed class ResultHistory
    {
        private const int MaxItems = 20;
        private readonly List<DictationResult> items = new List<DictationResult>();

        public ResultHistory(IReadOnlyList<DictationResult>? resumed = null)
        {
            if (resumed != null)
            {
                items.AddRange(resumed);
            }
        }

        public event EventHandler? Changed;

        public IReadOnlyList<DictationResult> Items => items;

        public DictationResult? Latest => items.Count > 0 ? items[0] : null;

        public DictationResult Add(DictationResult result)
        {
            items.Insert(0, result);
            if (items.Count > MaxItems)
            {
                items.RemoveRange(MaxItems, items.Count - MaxItems);
            }

            Changed?.Invoke(this, EventArgs.Empty);
            return result;
        }

        public void NotifyChanged()
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Clear()
        {
            items.Clear();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Parses the update hand-over: a JSON array, newest first, of {Text, Time (round-trip ISO), Status (0..5), Note, Model}.
        /// Model is optional ("cohere"/"whisper"); older hand-overs without it still load.
        /// Anything malformed rejects the whole input; the failure reason never contains result text.
        /// </summary>
        public static bool TryParseResume(string json, out List<DictationResult> resumed, out string failure)
        {
            resumed = new List<DictationResult>();
            try
            {
                using JsonDocument document = JsonDocument.Parse(json);
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Array)
                {
                    failure = "root is not an array";
                    return false;
                }

                if (root.GetArrayLength() > MaxItems)
                {
                    failure = "more than " + MaxItems + " items";
                    return false;
                }

                int index = 0;
                foreach (JsonElement element in root.EnumerateArray())
                {
                    if (!TryParseItem(element, out DictationResult? result, out string reason))
                    {
                        resumed.Clear();
                        failure = "item " + index + ": " + reason;
                        return false;
                    }

                    resumed.Add(result!);
                    index++;
                }

                failure = string.Empty;
                return true;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                resumed.Clear();
                failure = "invalid JSON or string";
                return false;
            }
        }

        private static bool TryParseItem(JsonElement element, out DictationResult? result, out string failure)
        {
            result = null;
            if (element.ValueKind != JsonValueKind.Object)
            {
                failure = "not an object";
                return false;
            }

            string? text = null;
            DateTime? time = null;
            ResultStatus? status = null;
            string? note = null;
            bool hasNote = false;
            string? model = null;
            bool hasModel = false;
            foreach (JsonProperty property in element.EnumerateObject())
            {
                switch (property.Name)
                {
                    case "Text" when text == null && property.Value.ValueKind == JsonValueKind.String:
                        text = property.Value.GetString();
                        break;
                    case "Time" when time == null && property.Value.ValueKind == JsonValueKind.String:
                        // System.Text.Json trims trailing fractional zeros, including the decimal point for whole seconds.
                        const string timestamp = "yyyy'-'MM'-'dd'T'HH':'mm':'ss.FFFFFFFK";
                        if (!DateTime.TryParseExact(property.Value.GetString(), timestamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime parsed))
                        {
                            failure = "Time is not a round-trip timestamp";
                            return false;
                        }

                        time = parsed;
                        break;
                    case "Status" when status == null && property.Value.ValueKind == JsonValueKind.Number:
                        if (!property.Value.TryGetInt32(out int value) || value < (int)ResultStatus.Pending || value > (int)ResultStatus.PartialRecognition)
                        {
                            failure = "Status out of range";
                            return false;
                        }

                        status = (ResultStatus)value;
                        break;
                    case "Note" when !hasNote && (property.Value.ValueKind == JsonValueKind.String || property.Value.ValueKind == JsonValueKind.Null):
                        note = property.Value.GetString();
                        hasNote = true;
                        break;
                    case "Model" when !hasModel && (property.Value.ValueKind == JsonValueKind.String || property.Value.ValueKind == JsonValueKind.Null):
                        model = property.Value.GetString();
                        if (model != null && model != "cohere" && model != "whisper")
                        {
                            failure = "Model is not cohere or whisper";
                            return false;
                        }

                        hasModel = true;
                        break;
                    default:
                        failure = "unexpected, duplicate or mistyped property";
                        return false;
                }
            }

            if (text == null || time == null || status == null || !hasNote)
            {
                failure = "missing Text, Time, Status or Note";
                return false;
            }

            result = new DictationResult(text, time.Value, status.Value, note, model);
            failure = string.Empty;
            return true;
        }
    }
}
