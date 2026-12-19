using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Hamster.Spelling;

namespace KoeType.Desktop
{
    internal sealed partial class MainWindow
    {
        private Button correctSelection = null!, applyOnce = null!, remember = null!;
        private LinkButton cancelCorrection = null!, newGroup = null!;
        private RuledTable correction = null!;
        private PillLabel correctionSource = null!;
        private Label dictionaryTitle = null!, emptyDictionary = null!;
        private TextBox replacement = null!;
        private TableLayoutPanel groupList = null!;
        private DictationResult? correctingResult;
        private int correctingStart;
        private string correctingSource = string.Empty;

        // The one open group editor: its group (null for a new one) and the fields as typed.
        private bool editingGroup;
        private int? editingIndex;
        private List<string> editorFields = new List<string>();
        private IReadOnlyList<string> editorOriginal = Array.Empty<string>();
        private IReadOnlyList<IReadOnlyList<string>> displayedGroups = Array.Empty<IReadOnlyList<string>>();
        private GroupEditor? editor;

        private void BuildCorrectionControls(TableLayoutPanel historyColumn)
        {
            correctSelection = MakeButton("correctSelection", false);
            correctSelection.Enabled = false;
            correctSelection.Click += (_, _) => BeginCorrection();
            resultButtons.Controls.Add(correctSelection);
            resultButtons.Controls.SetChildIndex(correctSelection, 1);

            // Opened under the actions: the selected words, the correct spelling, and what to do with it.
            correction = new RuledTable
            {
                Name = "correction", RuleTop = true, ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top, Margin = new Padding(0, 10, 0, 0),
                Padding = new Padding(0, 12, 0, 0), BackColor = Palette.Sheet,
            };
            correction.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            var line = new TableLayoutPanel
            {
                Name = "correctionLine", ColumnCount = 2, RowCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0),
            };
            line.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            line.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            correctionSource = new PillLabel { Name = "correctionSource", Font = transcriptFont, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 10, 0) };
            replacement = new TextBox { Name = "replacement", Font = transcriptFont, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0) };
            replacement.TextChanged += (_, _) => UpdateCorrectionActions();
            replacement.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    if (remember.Enabled) ApplyCorrection(true);
                }
            };
            line.Controls.Add(correctionSource, 0, 0);
            line.Controls.Add(replacement, 1, 0);
            AddRow(correction, line);

            applyOnce = MakeButton("applyOnce", false);
            remember = MakeButton("remember", true);
            cancelCorrection = new LinkButton(false) { Name = "cancelCorrection", Font = bodyFont, Anchor = AnchorStyles.Left, Margin = new Padding(0, 4, 0, 4) };
            applyOnce.Click += (_, _) => ApplyCorrection(false);
            remember.Click += (_, _) => ApplyCorrection(true);
            cancelCorrection.Click += (_, _) =>
            {
                CloseCorrection();
                selectedRow?.Focus();
                UpdateSelectionAction();
            };
            FlowLayoutPanel actions = new WrapFlow { Name = "correctionActions", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            actions.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            actions.Margin = new Padding(0, 6, 0, 0);
            actions.Controls.AddRange(new Control[] { applyOnce, remember, cancelCorrection });
            AddRow(correction, actions);
            AddRow(historyCard, correction);
            ShowCorrection(false);

            // Words to review: a title with "+ New group", then one light row per group of equal spellings.
            CardPanel card = Card("dictionaryCard");
            card.Padding = new Padding(20, 16, 20, 14);
            card.Margin = new Padding(0, 12, 0, 0);
            var head = new TableLayoutPanel
            {
                Name = "dictionaryHead", ColumnCount = 2, RowCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0),
            };
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            dictionaryTitle = new Label { Name = "dictionaryTitle", AutoSize = true, Font = rowTitleFont, ForeColor = Palette.Ink, Anchor = AnchorStyles.Left, Margin = new Padding(0), UseMnemonic = false };
            newGroup = new LinkButton(false) { Name = "newGroup", Font = bodyFont, Anchor = AnchorStyles.Right, Margin = new Padding(0) };
            newGroup.Click += (_, _) => OpenGroupEditor(null);
            head.Controls.Add(dictionaryTitle, 0, 0);
            head.Controls.Add(newGroup, 1, 0);
            AddRow(card, head);
            emptyDictionary = Wrap("emptyDictionary", bodyFont, Palette.InkFaint);
            emptyDictionary.Margin = new Padding(0, 6, 0, 2);
            AddRow(card, emptyDictionary);
            groupList = Column("dictionaryGroups");
            groupList.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            groupList.Margin = new Padding(0, 6, 0, 0);
            AddRow(card, groupList);
            AddRow(historyColumn, card);
            Activated += (_, _) => ReloadWords();
        }

        private void ReloadWords()
        {
            if (editingGroup || page != Page.History) return;
            controller.Dictionary.Refresh();
            if (displayedGroups != controller.Dictionary.Groups) RefreshDictionary();
        }

        private static string CorrectionText(string key, string ja, string en) =>
            UiLanguage.Text("desktop.dictionary." + key, ja, en);

        private string DictionaryError => CorrectionText("error", "辞書を更新できませんでした。", "Couldn't update the dictionary.");

        private static string Plus(string label) => (UiLanguage.IsJapanese ? "＋ " : "+ ") + label;

        private void ApplyCorrectionTexts()
        {
            correctSelection.Text = CorrectionText("correct", "選択した語句を修正", "Correct selection");
            replacement.AccessibleName = replacement.PlaceholderText = CorrectionText("replacement", "正しい表記", "Correct spelling");
            applyOnce.Text = CorrectionText("once", "今回だけ", "Just this time");
            remember.Text = CorrectionText("saveCandidate", "変換候補に登録", "Save as a suggestion");
            cancelCorrection.Text = CorrectionText("cancel", "キャンセル", "Cancel");
            groupList.AccessibleName = dictionaryTitle.Text = CorrectionText("watchWords", "要注意語", "Words to review");
            newGroup.Text = Plus(CorrectionText("newGroup", "新しい組", "New group"));
            emptyDictionary.Text = controller.Dictionary.Available
                ? CorrectionText("empty", "登録された単語はありません。", "No words saved.")
                : DictionaryError;
            RefreshDictionary(keepFocus: true);
        }

        // ------------------------------------------------------------------ words to review

        /// <summary>
        /// Rebuilds the rows, with the open editor in its group's place (a new group's on top). Focus goes to the row holding
        /// <paramref name="focusTerm"/>, or stays where it was when <paramref name="keepFocus"/> and that control survives.
        /// </summary>
        private void RefreshDictionary(string? focusTerm = null, bool keepFocus = false, string? flashTerm = null)
        {
            // An inference may have loaded a newer list while the editor was
            // open. Keep the row attached to the spelling the user opened.
            if (!editingGroup) displayedGroups = controller.Dictionary.Groups;
            var groups = displayedGroups;
            int focusedField = keepFocus ? editor?.FocusedField ?? -1 : -1;
            bool hadFocus = groupList.ContainsFocus;

            groupList.SuspendLayout();
            try
            {
                foreach (Control old in groupList.Controls.Cast<Control>().ToArray()) old.Dispose();
                groupList.Controls.Clear();
                groupList.RowStyles.Clear();
                groupList.RowCount = 0;
                editor = null;
                int tab = 0;
                if (editingGroup && editingIndex == null) AddGroupControl(editor = CreateEditor(), ref tab);
                for (int i = 0; i < groups.Count; i++)
                {
                    if (editingGroup && editingIndex == i)
                    {
                        AddGroupControl(editor = CreateEditor(), ref tab);
                        continue;
                    }
                    int index = i;
                    var row = new GroupRow(groups[i])
                    {
                        Name = "dictionaryGroup", Font = transcriptFont, Tag = i, RuleTop = groupList.Controls.Count != 0,
                        AccessibleName = CorrectionText("edit", "{terms}を編集", "Edit {terms}")
                            .Replace("{terms}", string.Join(UiLanguage.IsJapanese ? "、" : ", ", groups[i]), StringComparison.Ordinal),
                    };
                    row.Click += (_, _) => Later(() => OpenGroupEditor(index));
                    if (flashTerm != null && groups[i].Contains(flashTerm, StringComparer.Ordinal)) row.Flash();
                    AddGroupControl(row, ref tab);
                }
            }
            finally { groupList.ResumeLayout(true); }

            bool any = groupList.Controls.Count != 0;
            groupList.Visible = any;
            emptyDictionary.Visible = !any;
            newGroup.Enabled = controller.Dictionary.Available;

            if (focusTerm != null) FocusGroup(groups.ToList().FindIndex(g => g.Contains(focusTerm, StringComparer.Ordinal)));
            else if (keepFocus && hadFocus && editor != null) editor.FocusField(Math.Max(0, focusedField));
        }

        private void AddGroupControl(Control control, ref int tab)
        {
            control.TabIndex = tab++;
            AddRow(groupList, control);
        }

        private void FocusGroup(int index)
        {
            Control? row = groupList.Controls.OfType<GroupRow>().FirstOrDefault(r => r.Tag is int i && i == index);
            if (row != null) row.Focus();
            else newGroup.Focus();
        }

        private GroupEditor CreateEditor()
        {
            var box = new GroupEditor(this, editorFields, editingIndex != null)
            {
                Name = "groupEditor",
                AccessibleName = CorrectionText("editor", "表記の組", "Spellings"),
            };
            box.Changed += () => box.SaveEnabled = CanSaveGroup();
            // Each of these rebuilds the list and disposes the editor, so it runs after the key or click that asked for it.
            box.SaveRequested += () => Later(SaveGroup);
            box.CancelRequested += () => Later(CloseGroupEditor);
            box.RemoveRequested += () => Later(RemoveGroup);
            box.AddRequested += () => Later(() =>
            {
                editorFields.Add(string.Empty);
                RefreshDictionary();
                editor?.FocusField(editorFields.Count - 1);
            });
            box.FieldRemoved += n => Later(() =>
            {
                editorFields.RemoveAt(n);
                RefreshDictionary();
                editor?.FocusField(Math.Min(n, editorFields.Count - 1));
            });
            box.SaveEnabled = CanSaveGroup();
            return box;
        }

        private void Later(Action action)
        {
            if (IsHandleCreated) BeginInvoke(action);
            else action();
        }

        private bool CanSaveGroup()
        {
            IReadOnlyList<string> terms = CorrectionDictionary.CleanTerms(editorFields);
            return controller.Dictionary.Available && terms.Count >= 2 && !terms.SequenceEqual(editorOriginal);
        }

        /// <summary>Opens one editor in place of the group (or on top for a new one); another open editor closes unsaved.</summary>
        private void OpenGroupEditor(int? index)
        {
            var groups = displayedGroups;
            if (index is int i && (i < 0 || i >= groups.Count)) return;
            editingGroup = true;
            editingIndex = index;
            editorOriginal = index is int at ? groups[at].ToArray() : Array.Empty<string>();
            editorFields = index is int open ? groups[open].ToList() : new List<string> { string.Empty, string.Empty };
            RefreshDictionary();
            editor?.FocusField(0);
        }

        private void CloseGroupEditor()
        {
            int? index = editingIndex;
            editingGroup = false;
            controller.Dictionary.Refresh();
            RefreshDictionary();
            if (index is int i) FocusGroup(i);
            else newGroup.Focus();
        }

        private void SaveGroup()
        {
            if (!editingGroup || !CanSaveGroup()) return;
            IReadOnlyList<string> terms = CorrectionDictionary.CleanTerms(editorFields);
            if (!controller.Dictionary.TrySaveGroup(editingIndex, terms, editingIndex == null ? null : editorOriginal))
            {
                ShowDictionaryError();
                return;
            }
            editingGroup = false;
            RefreshDictionary(focusTerm: terms[0]);
        }

        private void RemoveGroup()
        {
            if (!editingGroup || editingIndex is not int index) return;
            if (!controller.Dictionary.TryRemoveGroup(index, editorOriginal))
            {
                ShowDictionaryError();
                return;
            }
            editingGroup = false;
            RefreshDictionary();
            FocusGroup(Math.Min(index, controller.Dictionary.Groups.Count - 1));
        }

        // ------------------------------------------------------------------ correcting a result

        private void UpdateSelectionAction()
        {
            if (correctingResult != null && (selectedRow?.SelectionStart != correctingStart || selectedRow.SelectedText != correctingSource))
                CloseCorrection();
            correctSelection.Enabled = correctingResult == null && !string.IsNullOrWhiteSpace(selectedRow?.SelectedText);
        }

        private void BeginCorrection()
        {
            if (selectedRow?.Tag is not DictationResult item || string.IsNullOrWhiteSpace(selectedRow.SelectedText)) return;
            correctingResult = item;
            correctingStart = selectedRow.SelectionStart;
            correctingSource = selectedRow.SelectedText;
            correctionSource.Text = correctingSource.Trim();
            // A grouped spelling starts on the next one in its group; anything else on itself, ready to be typed over.
            string source = correctingSource.Trim();
            controller.Dictionary.Refresh();
            IReadOnlyList<string>? group = controller.Dictionary.Groups.FirstOrDefault(g => g.Contains(source, StringComparer.Ordinal));
            replacement.Text = group != null ? group[(IndexOf(group, source) + 1) % group.Count] : source;
            ShowCorrection(true);
            correctSelection.Enabled = false;
            UpdateCorrectionActions();
            replacement.Focus();
            replacement.SelectAll();
        }

        private static int IndexOf(IReadOnlyList<string> group, string term)
        {
            for (int i = 0; i < group.Count; i++)
                if (group[i] == term) return i;
            return -1;
        }

        private void UpdateCorrectionActions()
        {
            string value = replacement.Text.Trim();
            bool valid = value.Length != 0 && value != correctingSource.Trim();
            applyOnce.Enabled = valid;
            remember.Enabled = valid && controller.Dictionary.Available;
        }

        private void ShowCorrection(bool shown)
        {
            correction.Visible = shown;
            historySearch.Enabled = !shown;
        }

        /// <summary>Esc inside an open correction or group editor closes it unchanged; elsewhere it closes the window.</summary>
        private bool CloseOpenEditing()
        {
            if (editingGroup && groupList.ContainsFocus)
            {
                Later(CloseGroupEditor);
                return true;
            }
            if (correctingResult != null && correction.ContainsFocus)
            {
                CloseCorrection();
                selectedRow?.Focus();
                UpdateSelectionAction();
                return true;
            }
            return false;
        }

        private void CloseCorrection()
        {
            correctingResult = null;
            correctingSource = string.Empty;
            ShowCorrection(false);
            replacement.Clear();
            correctSelection.Enabled = false;
        }

        private void ApplyCorrection(bool save)
        {
            if (correctingResult == null || selectedRow?.Tag != correctingResult ||
                selectedRow.SelectionStart != correctingStart || selectedRow.SelectedText != correctingSource) return;
            var item = correctingResult;
            // RichEdit counts CRLF as one character; preserve the original text for the dictionary and result.
            int start = SourceOffset(item.Text, correctingStart);
            int end = SourceOffset(item.Text, correctingStart + correctingSource.Length);
            string correct = replacement.Text.Trim();
            if (save && !controller.Dictionary.TryAddEquivalent(item.Text[start..end], correct))
            {
                ShowDictionaryError();
                return;
            }
            item.Text = item.Text[..start] + correct + item.Text[end..];
            CloseCorrection();
            selectedRow.Focus();
            if (save)
            {
                // Saving can join groups and move rows, so an open editor would point at another group.
                editingGroup = false;
                RefreshDictionary(flashTerm: correct);
            }
            history.NotifyChanged();
        }

        private static int SourceOffset(string source, int displayOffset)
        {
            int index = 0;
            while (displayOffset-- > 0 && index < source.Length)
            {
                if (source[index++] == '\r' && index < source.Length && source[index] == '\n') index++;
            }
            return index;
        }

        private void ShowDictionaryError() =>
            MessageBox.Show(this, DictionaryError, dictionaryTitle.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
