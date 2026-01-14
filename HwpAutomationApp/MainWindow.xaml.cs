using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;

namespace HwpAutomationApp;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    private static readonly HttpClient Http = new();
    private dynamic? _hwp;
    private const int PageTextMaskAll = unchecked((int)0xffffffff);
    private const int PageTextMaskTable = 0x01;
    private static readonly char[] LabelSeparators = { ':', '\uFF1A' };

    public MainWindow()
    {
        InitializeComponent();
        TryLaunchHwpOnStartup();
    }

    private void LaunchHwp_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            EnsureHwp();
            AppendLog("HWP launched.");
        }
        catch (Exception ex)
        {
            AppendLog($"Error: {ex.Message}");
        }
    }

    private async void OpenDocument_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            EnsureHwp();
            var dialog = new OpenFileDialog
            {
                Filter = "Hancom Files (*.hwp;*.hwpx)|*.hwp;*.hwpx|All Files (*.*)|*.*"
            };
            if (dialog.ShowDialog() == true)
            {
                OpenDocument(dialog.FileName);
                AppendLog($"Opened: {dialog.FileName}");
                if (ApplyPromptOnOpenCheck.IsChecked == true)
                {
                    await ApplyPromptAsync();
                }
            }
        }
        catch (Exception ex)
        {
            AppendLog($"Error: {ex.Message}");
        }
    }

    private void TryLaunchHwpOnStartup()
    {
        try
        {
            EnsureHwp();
            AppendLog("HWP launched on startup.");
        }
        catch (Exception ex)
        {
            AppendLog($"Startup HWP launch failed: {ex.Message}");
        }
    }

    private void CreateFillTable_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            EnsureHwp();
            CreateTable(3, 3);
            FillTableCells(
                new[]
                {
                    new[] { "Name", "Role", "Phone" },
                    new[] { "Gildong Hong", "Manager", "010-1234-5678" },
                    new[] { "Younghee Kim", "Designer", "010-2222-3333" },
                }
            );
            AppendLog("Table created and filled.");
        }
        catch (Exception ex)
        {
            AppendLog($"Error: {ex.Message}");
        }
    }

    private async void SendPrompt_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await ApplyPromptAsync();
        }
        catch (Exception ex)
        {
            AppendLog($"Error: {ex.Message}");
        }
    }

    private async Task ApplyPromptAsync()
    {
        var prompt = (PromptBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(prompt))
        {
            AppendLog("Prompt is empty.");
            return;
        }

        EnsureHwp();
        var labels = ExtractLabelsFromDocument();
        var plan = await CallOpenAiPlanAsync(prompt, labels);
        var steps = plan.Steps ?? Array.Empty<OpenAiStep>();
        if (steps.Length == 0)
        {
            AppendLog("No steps returned by OpenAI.");
            return;
        }

        foreach (var step in steps)
        {
            ExecuteStep(step);
        }
    }

    private dynamic EnsureHwp()
    {
        if (_hwp != null)
        {
            return _hwp;
        }

        var type = Type.GetTypeFromProgID("HWPFrame.HwpObject.2")
                   ?? Type.GetTypeFromProgID("HWPFrame.HwpObject");
        if (type == null)
        {
            throw new InvalidOperationException("HWP COM object not found.");
        }

        var hwp = (dynamic)(Activator.CreateInstance(type)
                  ?? throw new InvalidOperationException("Failed to create HWP COM object."));
        _hwp = hwp;
        try
        {
            hwp.RegisterModule("FilePathCheckDLL", "SecurityModule");
        }
        catch
        {
            // RegisterModule may fail depending on installation; ignore.
        }

        hwp.Run("FileNew");
        return hwp;
    }

    private void OpenDocument(string path)
    {
        var hwp = EnsureHwp();
        try
        {
            hwp.Open(path, "", "");
        }
        catch
        {
            hwp.Run("FileOpen");
        }
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        try
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                return;
            }

            var files = (string[]?)e.Data.GetData(DataFormats.FileDrop);
            if (files == null || files.Length == 0)
            {
                return;
            }

            var path = files[0];
            if (!IsHwpFile(path))
            {
                AppendLog("Unsupported file. Please drop a .hwp or .hwpx file.");
                return;
            }

            OpenDocument(path);
            AppendLog($"Opened: {path}");
            if (ApplyPromptOnOpenCheck.IsChecked == true)
            {
                await ApplyPromptAsync();
            }
        }
        catch (Exception ex)
        {
            AppendLog($"Error: {ex.Message}");
        }
    }

    private static bool IsHwpFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext == ".hwp" || ext == ".hwpx";
    }

    private static async Task<OpenAiPlan> CallOpenAiPlanAsync(string prompt, string[] labels)
    {
        var apiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException("OPENAI_API_KEY is not set.");
        }

        var model = Environment.GetEnvironmentVariable("OPENAI_MODEL") ?? "gpt-4.1-mini";
        var labelHint = labels.Length > 0
            ? "Known form labels: [" + string.Join(", ", labels) + "]. " +
              "If the user provides values for these, use fill_by_labels_auto."
            : "No known form labels.";
        var payload = new
        {
            model,
            messages = new[]
            {
                new
                {
                    role = "system",
                    content =
                        "Convert the user request into a JSON plan. " +
                        "Return JSON only with this shape: " +
                        "{\"steps\":[{\"action\":\"insert_text\"|\"break_paragraph\"|\"create_table\"|\"fill_table_cells\"|\"set_char_shape\"," +
                        "\"fill_by_labels\"|\"fill_by_labels_auto\",\"text\":string,\"rows\":number,\"cols\":number," +
                        "\"cells\":string[][],\"items\":[{\"label\":string,\"value\":string,\"confidence\":number,\"mode\":\"insert\"|\"update\"}]," +
                        "\"style\":{\"bold\":boolean," +
                        "\"italic\":boolean,\"underline\":boolean,\"font_name\":string,\"font_size\":number}}]}. " +
                        "If the user asks to create a table without sizes, default to 3x3. " +
                        "If the user provides label/value pairs for a form, use fill_by_labels_auto with items and confidence (0..1). " +
                        "If the user asks to modify/update existing values, set mode to update for those items. " +
                        "Use insert_text for normal text output in Korean. " +
                        "Use break_paragraph to end a paragraph. " +
                        "Only return the JSON. " +
                        labelHint
                },
                new { role = "user", content = prompt }
            },
            temperature = 0.2,
            response_format = new { type = "json_object" }
        };

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "https://api.openai.com/v1/chat/completions"
        );
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Content = new StringContent(
            JsonSerializer.Serialize(payload),
            Encoding.UTF8,
            "application/json"
        );

        using var response = await Http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync();
        using var doc = await JsonDocument.ParseAsync(stream);
        var content = doc.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString();

        if (string.IsNullOrWhiteSpace(content))
        {
            return new OpenAiPlan();
        }

        try
        {
            var options = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            };
            var plan = JsonSerializer.Deserialize<OpenAiPlan>(content, options) ?? new OpenAiPlan();
            if (plan.Steps == null || plan.Steps.Length == 0)
            {
                if (!string.IsNullOrWhiteSpace(plan.Action))
                {
                    plan.Steps = new[]
                    {
                        new OpenAiStep
                        {
                            Action = plan.Action,
                            Text = plan.Text,
                            Rows = plan.Rows,
                            Cols = plan.Cols,
                            Cells = plan.Cells,
                            Items = plan.Items,
                            Style = plan.Style
                        }
                    };
                }
            }
            return plan;
        }
        catch
        {
            return new OpenAiPlan
            {
                Steps = new[]
                {
                    new OpenAiStep
                    {
                        Action = "insert_text",
                        Text = content
                    }
                }
            };
        }
    }

    private sealed class OpenAiPlan
    {
        public OpenAiStep[]? Steps { get; set; }
        public string? Action { get; set; }
        public int Rows { get; set; }
        public int Cols { get; set; }
        public string? Text { get; set; }
        public string[][]? Cells { get; set; }
        public OpenAiFillItem[]? Items { get; set; }
        public OpenAiTextStyle? Style { get; set; }
    }

    private sealed class OpenAiStep
    {
        public string? Action { get; set; }
        public string? Text { get; set; }
        public int Rows { get; set; }
        public int Cols { get; set; }
        public string[][]? Cells { get; set; }
        public OpenAiFillItem[]? Items { get; set; }
        public OpenAiTextStyle? Style { get; set; }
    }

    private sealed class OpenAiTextStyle
    {
        public bool? Bold { get; set; }
        public bool? Italic { get; set; }
        public bool? Underline { get; set; }
        public string? FontName { get; set; }
        public int? FontSize { get; set; }
    }

    private sealed class OpenAiFillItem
    {
        public string? Label { get; set; }
        public string? Value { get; set; }
        public double? Confidence { get; set; }
        public string? Mode { get; set; }
    }

    private void CreateTable(int rows, int cols)
    {
        var hwp = EnsureHwp();
        try
        {
            hwp.HAction.GetDefault("TableCreate", hwp.HParameterSet.HTableCreation.HSet);
            TrySetProperty(hwp.HParameterSet.HTableCreation, "Rows", rows);
            TrySetProperty(hwp.HParameterSet.HTableCreation, "Cols", cols);
            hwp.HAction.Execute("TableCreate", hwp.HParameterSet.HTableCreation.HSet);
        }
        catch
        {
            hwp.Run("TableCreate");
        }
    }

    private void ExecuteStep(OpenAiStep step)
    {
        var action = (step.Action ?? string.Empty).Trim().ToLowerInvariant();
        switch (action)
        {
            case "insert_text":
                if (step.Style != null)
                {
                    ApplyCharShape(step.Style);
                }
                if (!string.IsNullOrWhiteSpace(step.Text))
                {
                    InsertText(step.Text);
                }
                AppendLog("Inserted text.");
                break;
            case "break_paragraph":
                InsertParagraphBreak();
                AppendLog("Paragraph break.");
                break;
            case "create_table":
                var rows = step.Rows > 0 ? step.Rows : 3;
                var cols = step.Cols > 0 ? step.Cols : 3;
                CreateTable(rows, cols);
                AppendLog($"Table created: {rows}x{cols}.");
                break;
            case "fill_table_cells":
                if (step.Cells != null && step.Cells.Length > 0)
                {
                    FillTableCells(step.Cells);
                    AppendLog("Table filled.");
                }
                else
                {
                    AppendLog("No table cells provided.");
                }
                break;
            case "set_char_shape":
                if (step.Style != null)
                {
                    ApplyCharShape(step.Style);
                    AppendLog("Applied text style.");
                }
                else
                {
                    AppendLog("No style provided.");
                }
                break;
            case "fill_by_labels":
                if (step.Items != null && step.Items.Length > 0)
                {
                    FillByLabels(step.Items);
                    AppendLog("Filled labels.");
                }
                else
                {
                    AppendLog("No label items provided.");
                }
                break;
            case "fill_by_labels_auto":
                if (step.Items != null && step.Items.Length > 0)
                {
                    FillByLabelsAuto(step.Items);
                    AppendLog("Auto-filled labels.");
                }
                else
                {
                    AppendLog("No label items provided.");
                }
                break;
            default:
                AppendLog($"Unknown action: {action}");
                break;
        }
    }

    private void InsertParagraphBreak()
    {
        RunAction("BreakPara");
    }

    private void ApplyCharShape(OpenAiTextStyle style)
    {
        var hwp = EnsureHwp();
        try
        {
            hwp.HAction.GetDefault("CharShape", hwp.HParameterSet.HCharShape.HSet);

            if (style.Bold.HasValue)
            {
                TrySetProperty(hwp.HParameterSet.HCharShape, "Bold", style.Bold.Value ? 1 : 0);
            }
            if (style.Italic.HasValue)
            {
                TrySetProperty(hwp.HParameterSet.HCharShape, "Italic", style.Italic.Value ? 1 : 0);
            }
            if (style.Underline.HasValue)
            {
                TrySetProperty(
                    hwp.HParameterSet.HCharShape,
                    "UnderlineType",
                    style.Underline.Value ? 1 : 0
                );
            }
            if (!string.IsNullOrWhiteSpace(style.FontName))
            {
                var fontName = style.FontName;
                TrySetProperty(hwp.HParameterSet.HCharShape, "FaceNameHangul", fontName);
                TrySetProperty(hwp.HParameterSet.HCharShape, "FaceNameLatin", fontName);
                TrySetProperty(hwp.HParameterSet.HCharShape, "FaceNameHanja", fontName);
                TrySetProperty(hwp.HParameterSet.HCharShape, "FaceNameJapanese", fontName);
                TrySetProperty(hwp.HParameterSet.HCharShape, "FaceNameOther", fontName);
                TrySetProperty(hwp.HParameterSet.HCharShape, "FaceNameSymbol", fontName);
                TrySetProperty(hwp.HParameterSet.HCharShape, "FaceNameUser", fontName);
            }
            if (style.FontSize.HasValue && style.FontSize.Value > 0)
            {
                var size = style.FontSize.Value;
                TrySetProperty(hwp.HParameterSet.HCharShape, "Height", ToHwpUnit(size));
            }

            hwp.HAction.Execute("CharShape", hwp.HParameterSet.HCharShape.HSet);
        }
        catch
        {
            // Ignore styling failures.
        }
    }

    private void FillByLabels(OpenAiFillItem[] items, bool forceUpdate = false)
    {
        foreach (var item in items)
        {
            var label = (item.Label ?? string.Empty).Trim();
            var value = (item.Value ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(label) || string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            var wantUpdate = forceUpdate ||
                             string.Equals(item.Mode, "update", StringComparison.OrdinalIgnoreCase);
            if (TryFillTableCellByLabel(label, value))
            {
                continue;
            }
            if (TryReplaceTableLineForLabel(label, value))
            {
                continue;
            }
            if (wantUpdate)
            {
                if (ReplaceLabelLine(label, value))
                {
                    continue;
                }
            }
            else
            {
                var already = DocumentContains($"{label}: {value}")
                    || DocumentContains($"{label}:{value}");
                if (already)
                {
                    continue;
                }
            }

            if (TryReplaceAll($"{label}:", $"{label}: {value}"))
            {
                continue;
            }
            if (TryReplaceAll($"{label} :", $"{label} : {value}"))
            {
                continue;
            }
        }
    }

    private void FillByLabelsAuto(OpenAiFillItem[] items)
    {
        const double threshold = 0.65;
        foreach (var item in items)
        {
            var confidence = item.Confidence ?? 0.0;
            if (confidence < threshold)
            {
                continue;
            }
            var wantUpdate = string.Equals(item.Mode, "update", StringComparison.OrdinalIgnoreCase);
            FillByLabels(new[] { item }, wantUpdate);
        }
    }

    private bool TryFillTableCellByLabel(string label, string value)
    {
        var hwp = EnsureHwp();
        try
        {
            var found = FindFirst(label);
            var attempts = 0;
            while (found && attempts < 20)
            {
                attempts++;
                if (TryFillNeighborCell("TableRightCell", value))
                {
                    return true;
                }
                if (TryFillNeighborCell("TableLowerCell", value))
                {
                    return true;
                }
                if (TryFillInPlace(label, value))
                {
                    return true;
                }
                found = FindNext();
            }
        }
        catch
        {
            // Ignore table fill failures.
        }
        return false;
    }

    private bool TryReplaceTableLineForLabel(string label, string value)
    {
        var hwp = EnsureHwp();
        try
        {
            var pageCount = (int)hwp.PageCount;
            for (var i = 0; i < pageCount; i++)
            {
                var text = GetPageTextSafe(i);
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                string? prevLine = null;
                foreach (var rawLine in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var line = rawLine.Trim();
                    if (line.Length == 0)
                    {
                        prevLine = rawLine;
                        continue;
                    }

                    var normalizedLine = NormalizeLabelText(line);
                    var normalizedLabel = NormalizeLabelText(label);

                    if (!line.Contains('\t'))
                    {
                        if (!string.IsNullOrWhiteSpace(prevLine))
                        {
                            var prevLabel = NormalizeLabelText(prevLine);
                            if (prevLabel.Equals(normalizedLabel, StringComparison.OrdinalIgnoreCase))
                            {
                                if (TryReplaceAll(line, value))
                                {
                                    return true;
                                }
                            }
                        }

                        prevLine = rawLine;
                        continue;
                    }

                    var cells = line.Split('\t');
                    var updated = false;
                    for (var c = 0; c < cells.Length; c++)
                    {
                        var cell = cells[c].Trim();
                        var normalizedCell = NormalizeLabelText(cell);
                        if (normalizedCell.Equals(normalizedLabel, StringComparison.OrdinalIgnoreCase))
                        {
                            if (c + 1 < cells.Length)
                            {
                                cells[c + 1] = value;
                                updated = true;
                                break;
                            }
                        }
                        if (normalizedCell.StartsWith(normalizedLabel + ":", StringComparison.OrdinalIgnoreCase) ||
                            normalizedCell.StartsWith(normalizedLabel + " :", StringComparison.OrdinalIgnoreCase))
                        {
                            cells[c] = $"{label}: {value}";
                            updated = true;
                            break;
                        }
                    }

                    if (updated)
                    {
                        var newLine = string.Join("\t", cells);
                        if (TryReplaceAll(line, newLine))
                        {
                            return true;
                        }
                    }
                    prevLine = rawLine;
                }
            }
        }
        catch
        {
            // Ignore replacement failures.
        }

        return false;
    }

    private bool TryFillNeighborCell(string moveAction, string value)
    {
        RunActionSafe("Cancel");
        if (!RunActionSafe("TableCellBlock"))
        {
            return false;
        }
        if (!RunActionSafe(moveAction))
        {
            return false;
        }
        ClearCurrentCell();
        InsertText(value);
        return true;
    }

    private bool TryFillInPlace(string label, string value)
    {
        var hwp = EnsureHwp();
        try
        {
            hwp.HAction.Run("Cancel");
        }
        catch
        {
            // Ignore cancel failures.
        }

        if (TryReplaceAll($"{label}:", $"{label}: {value}"))
        {
            return true;
        }
        if (TryReplaceAll($"{label} :", $"{label} : {value}"))
        {
            return true;
        }

        try
        {
            InsertText(" " + value);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private bool FindFirst(string text)
    {
        var hwp = EnsureHwp();
        try
        {
            hwp.HAction.GetDefault("ForwardFind", hwp.HParameterSet.HFindReplace.HSet);
            TrySetProperty(hwp.HParameterSet.HFindReplace, "FindString", text);
            TrySetProperty(hwp.HParameterSet.HFindReplace, "Direction", 2);
            TrySetProperty(hwp.HParameterSet.HFindReplace, "IgnoreMessage", 1);
            return (bool)hwp.HAction.Execute("ForwardFind", hwp.HParameterSet.HFindReplace.HSet);
        }
        catch
        {
            return false;
        }
    }

    private bool FindNext()
    {
        var hwp = EnsureHwp();
        try
        {
            hwp.HAction.GetDefault("RepeatFind", hwp.HParameterSet.HFindReplace.HSet);
            TrySetProperty(hwp.HParameterSet.HFindReplace, "IgnoreMessage", 1);
            return (bool)hwp.HAction.Execute("RepeatFind", hwp.HParameterSet.HFindReplace.HSet);
        }
        catch
        {
            return false;
        }
    }

    private void ClearCurrentCell()
    {
        RunActionSafe("TableCellBlock");
        RunActionSafe("Delete");
        RunActionSafe("Cancel");
    }

    private bool RunActionSafe(string action)
    {
        var hwp = EnsureHwp();
        try
        {
            var result = hwp.HAction.Run(action);
            if (result is bool ok && !ok)
            {
                return false;
            }
            if (result is int intResult && intResult == 0)
            {
                return false;
            }
            return true;
        }
        catch
        {
            try
            {
                var result = hwp.Run(action);
                if (result is bool ok && !ok)
                {
                    return false;
                }
                if (result is int intResult && intResult == 0)
                {
                    return false;
                }
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    private bool ReplaceLabelLine(string label, string value)
    {
        var hwp = EnsureHwp();
        try
        {
            var pageCount = (int)hwp.PageCount;
            for (var i = 0; i < pageCount; i++)
            {
                var text = GetPageTextSafe(i);
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                foreach (var line in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var trimmed = line.Trim();
                    if (StartsWithLabel(trimmed, label))
                    {
                        var replaced = $"{label}: {value}";
                        if (TryReplaceAll(trimmed, replaced))
                        {
                            return true;
                        }
                    }
                }
            }
        }
        catch
        {
            // Ignore replacement failures.
        }

        return false;
    }

    private static bool StartsWithLabel(string line, string label)
    {
        if (line.StartsWith(label + ":", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (line.StartsWith(label + " :", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return false;
    }

    private static string NormalizeLabelText(string text)
    {
        return text.Replace(" ", string.Empty)
            .Replace("\t", string.Empty)
            .Replace("\u00A0", string.Empty)
            .Replace("\u3000", string.Empty)
            .Replace(":", string.Empty)
            .Replace("\uFF1A", string.Empty);
    }

    private string GetPageTextSafe(int pageIndex)
    {
        var hwp = EnsureHwp();
        try
        {
            return (string)hwp.GetPageText(pageIndex, PageTextMaskAll);
        }
        catch
        {
            try
            {
                return (string)hwp.GetPageText(pageIndex, PageTextMaskTable);
            }
            catch
            {
                return string.Empty;
            }
        }
    }

    private static string TrimLabelSuffix(string text)
    {
        return text.TrimEnd(':', '\uFF1A');
    }

    private static bool IsLabelCandidate(string text)
    {
        if (text.Length < 2 || text.Length > 30)
        {
            return false;
        }
        return ContainsLetter(text);
    }

    private static bool IsPlaceholderCell(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return true;
        }

        foreach (var ch in trimmed)
        {
            if (char.IsLetterOrDigit(ch))
            {
                return false;
            }
            if (ch != '_' && ch != '-' && ch != '.')
            {
                return false;
            }
        }

        return true;
    }

    private string[] ExtractLabelsFromDocument()
    {
        var hwp = EnsureHwp();
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var pageCount = (int)hwp.PageCount;
            for (var i = 0; i < pageCount; i++)
            {
                var text = GetPageTextSafe(i);
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                foreach (var line in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var idx = line.IndexOfAny(LabelSeparators);
                    if (idx > 0)
                    {
                        var label = line[..idx].Trim();
                        if (IsLabelCandidate(label))
                        {
                            labels.Add(label);
                        }
                    }

                    if (!line.Contains('\t'))
                    {
                        continue;
                    }

                    var cells = line.Split('\t');
                    for (var c = 0; c < cells.Length; c++)
                    {
                        var cell = cells[c].Trim();
                        if (cell.Length == 0)
                        {
                            continue;
                        }

                        var label = TrimLabelSuffix(cell);
                        if (!IsLabelCandidate(label))
                        {
                            continue;
                        }

                        if (cell.Length != label.Length)
                        {
                            labels.Add(label);
                            continue;
                        }

                        if (c == 0 || (c + 1 < cells.Length && IsPlaceholderCell(cells[c + 1])))
                        {
                            labels.Add(label);
                        }
                    }
                }
            }
        }
        catch
        {
            // Ignore extraction failures.
        }

        return labels.Take(50).ToArray();
    }

    private static bool ContainsLetter(string text)
    {
        foreach (var ch in text)
        {
            if (char.IsLetter(ch))
            {
                return true;
            }
        }
        return false;
    }

    private bool DocumentContains(string needle)
    {
        if (string.IsNullOrWhiteSpace(needle))
        {
            return false;
        }

        var hwp = EnsureHwp();
        try
        {
            var pageCount = (int)hwp.PageCount;
            for (var i = 0; i < pageCount; i++)
            {
                var text = GetPageTextSafe(i);
                if (!string.IsNullOrEmpty(text) && text.Contains(needle))
                {
                    return true;
                }
            }
        }
        catch
        {
            // Ignore if text extraction fails.
        }

        return false;
    }

    private bool TryReplaceAll(string find, string replace)
    {
        if (string.IsNullOrWhiteSpace(find))
        {
            return false;
        }

        var hwp = EnsureHwp();
        try
        {
            hwp.HAction.GetDefault("AllReplace", hwp.HParameterSet.HFindReplace.HSet);
            TrySetProperty(hwp.HParameterSet.HFindReplace, "FindString", find);
            TrySetProperty(hwp.HParameterSet.HFindReplace, "ReplaceString", replace);
            TrySetProperty(hwp.HParameterSet.HFindReplace, "Direction", 2);
            TrySetProperty(hwp.HParameterSet.HFindReplace, "ReplaceMode", 1);
            TrySetProperty(hwp.HParameterSet.HFindReplace, "IgnoreMessage", 1);
            hwp.HAction.Execute("AllReplace", hwp.HParameterSet.HFindReplace.HSet);
            return true;
        }
        catch
        {
            try
            {
                hwp.HAction.GetDefault("ExecReplace", hwp.HParameterSet.HFindReplace.HSet);
                TrySetProperty(hwp.HParameterSet.HFindReplace, "FindString", find);
                TrySetProperty(hwp.HParameterSet.HFindReplace, "ReplaceString", replace);
                TrySetProperty(hwp.HParameterSet.HFindReplace, "Direction", 2);
                TrySetProperty(hwp.HParameterSet.HFindReplace, "ReplaceMode", 1);
                TrySetProperty(hwp.HParameterSet.HFindReplace, "IgnoreMessage", 1);
                hwp.HAction.Execute("ExecReplace", hwp.HParameterSet.HFindReplace.HSet);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    private int ToHwpUnit(int pointSize)
    {
        var hwp = EnsureHwp();
        try
        {
            return (int)hwp.PointToHwpUnit(pointSize);
        }
        catch
        {
            return pointSize * 100;
        }
    }

    private void FillTableCells(string[][] cells)
    {
        var hwp = EnsureHwp();
        if (cells.Length == 0)
        {
            return;
        }

        var rows = cells.Length;
        var cols = 0;
        foreach (var row in cells)
        {
            if (row.Length > cols)
            {
                cols = row.Length;
            }
        }

        for (var r = 0; r < rows; r++)
        {
            var row = cells[r];
            for (var c = 0; c < cols; c++)
            {
                var text = c < row.Length ? row[c] ?? string.Empty : string.Empty;
                if (!string.IsNullOrWhiteSpace(text))
                {
                    InsertText(text);
                }

                if (c < cols - 1)
                {
                    RunAction("TableRightCell");
                }
            }

            if (r < rows - 1)
            {
                for (var back = 0; back < cols - 1; back++)
                {
                    RunAction("TableLeftCell");
                }
                RunAction("TableLowerCell");
            }
        }
    }

    private void InsertText(string text)
    {
        var hwp = EnsureHwp();
        try
        {
            hwp.HAction.GetDefault("InsertText", hwp.HParameterSet.HInsertText.HSet);
            hwp.HParameterSet.HInsertText.Text = text;
            hwp.HAction.Execute("InsertText", hwp.HParameterSet.HInsertText.HSet);
        }
        catch
        {
            hwp.InsertText(text);
        }
    }

    private void RunAction(string action)
    {
        var hwp = EnsureHwp();
        try
        {
            hwp.HAction.Run(action);
        }
        catch
        {
            hwp.Run(action);
        }
    }

    private static bool TrySetProperty(object target, string name, object value)
    {
        try
        {
            target.GetType().InvokeMember(
                name,
                BindingFlags.SetProperty,
                null,
                target,
                new[] { value }
            );
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void AppendLog(string message)
    {
        LogBox.AppendText(message + Environment.NewLine);
        LogBox.ScrollToEnd();
    }
}



