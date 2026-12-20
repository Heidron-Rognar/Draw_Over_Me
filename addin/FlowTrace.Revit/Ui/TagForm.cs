using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;
using FlowTrace.Core;
using FlowTrace.Core.Cad;
using FlowTrace.Core.Config;
using FlowTrace.Core.Tags;

namespace FlowTrace.Ui
{
    /// <summary>
    /// Where the size tags come from and how they are placed. Revit hides the text inside an imported
    /// or linked DWG, so FlowTrace reads the drawing file itself - the linked DWG, or a DXF / CSV
    /// export - and this window lets the user test the join before it is saved.
    /// </summary>
    public sealed class TagForm : Form
    {
        private readonly Autodesk.Revit.DB.Document _doc;
        private readonly ScanResult _scan;

        private readonly TextBox _sourcePath;
        private readonly ComboBox _sourceKind;
        private readonly ComboBox _units;
        private readonly ComboBox _alignment;
        private readonly NumericUpDown _maxDistance;
        private readonly NumericUpDown _maxLeader;
        private readonly CheckBox _overrideExisting;
        private readonly CheckBox _allowAmbiguous;
        private readonly CheckBox _enabled;
        private readonly TextBox _result;
        private readonly Label _status;

        public TagForm(Autodesk.Revit.DB.Document doc, ScanResult scan, FlowTraceConfig config)
        {
            _doc = doc;
            _scan = scan;
            Config = config.Clone();

            Text = "FlowTrace - size tags";
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(780, 660);
            MinimumSize = new Size(680, 600);
            Font = new Font("Segoe UI", 9F);
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;

            TagsOptions tags = Config.Tags;

            _enabled = new CheckBox
            {
                Text = "Read duct and pipe sizes from the drawing's tags (recommended)",
                Checked = tags.Enabled,
                AutoSize = true,
                Margin = new Padding(12, 10, 12, 2)
            };
            _enabled.CheckedChanged += delegate { UpdateEnabledState(); };

            Label explanation = new Label
            {
                AutoSize = false,
                Dock = DockStyle.Fill,
                Padding = new Padding(12, 2, 12, 6),
                Text = "Revit does not expose text from imported or linked CAD, so FlowTrace reads the DWG itself "
                    + "(or a DXF / CSV of the same drawing when you have one). Tags are placed by position and a tag "
                    + "always wins over a layer-name or measured size. A run whose tag cannot be read stays flagged - "
                    + "nothing is guessed."
            };

            _sourcePath = new TextBox { Dock = DockStyle.Fill, Text = tags.SourceFile ?? "" };
            _sourceKind = MakeCombo(new[] { "auto", "dwg", "dxf", "csv" }, tags.SourceKind);
            _units = MakeCombo(new[] { "auto", "mm", "cm", "m", "inch", "ft" }, tags.LabelUnits);
            _alignment = MakeCombo(new[] { "auto", "import-transform", "identity", "bounds-fit" }, tags.Alignment);

            _maxDistance = MakeNumeric(50, 5000, (decimal)tags.MaxDistanceMm, 10, "mm");
            _maxLeader = MakeNumeric(tags.MaxDistanceMm, 20000, (decimal)tags.MaxLeaderMm, 50, "mm");

            _overrideExisting = new CheckBox
            {
                Text = "Let a tag replace a size that came from a layer rule or from measured edges",
                Checked = tags.OverrideExisting,
                AutoSize = true,
                Margin = new Padding(0, 6, 0, 0)
            };
            _allowAmbiguous = new CheckBox
            {
                Text = "Allow a tag that is almost as close to a second run (off = report it instead)",
                Checked = tags.AllowAmbiguous,
                AutoSize = true,
                Margin = new Padding(0, 2, 0, 0)
            };

            _status = new Label
            {
                AutoSize = false,
                Dock = DockStyle.Fill,
                Padding = new Padding(12, 4, 12, 4),
                Text = "Not tested yet. Use 'Test' to see how many tags land on a run."
            };

            _result = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                WordWrap = true,
                BackColor = Color.White,
                Margin = new Padding(12, 4, 12, 4)
            };

            Panel fields = BuildFields();
            Panel buttons = BuildButtons();

            TableLayoutPanel layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 6
            };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30F));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56F));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 272F));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26F));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46F));
            layout.Controls.Add(_enabled, 0, 0);
            layout.Controls.Add(explanation, 0, 1);
            layout.Controls.Add(fields, 0, 2);
            layout.Controls.Add(_result, 0, 3);
            layout.Controls.Add(_status, 0, 4);
            layout.Controls.Add(buttons, 0, 5);
            Controls.Add(layout);

            UpdateEnabledState();
        }

        public FlowTraceConfig Config { get; private set; }

        private Panel BuildFields()
        {
            TableLayoutPanel table = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 9,
                Padding = new Padding(12, 2, 12, 2)
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 168F));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 108F));
            float[] rowHeights = { 26F, 26F, 26F, 26F, 26F, 26F, 26F, 52F, 24F };
            foreach (float height in rowHeights)
            {
                table.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            }

            AddRow(table, 0, "Tag file (DWG, DXF or CSV)", _sourcePath, MakeButton("Browse...", Browse));
            AddRow(table, 1, "", new Label
            {
                Text = "Leave empty to read the linked DWG itself, then a DXF / labels.csv next to it.",
                AutoSize = true,
                ForeColor = Color.DimGray
            }, MakeButton("Use CAD link", UseLink));

            AddRow(table, 2, "File type", _sourceKind, null);
            AddRow(table, 3, "Drawing units", _units, null);
            AddRow(table, 4, "Placement", _alignment, null);
            AddRow(table, 5, "Tag counts if within", _maxDistance, null);
            AddRow(table, 6, "Never beyond", _maxLeader, null);

            FlowLayoutPanel checks = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = false
            };
            checks.Controls.Add(_overrideExisting);
            checks.Controls.Add(_allowAmbiguous);
            table.Controls.Add(checks, 0, 7);
            table.SetColumnSpan(checks, 3);

            Label hint = new Label
            {
                AutoSize = true,
                ForeColor = Color.DimGray,
                Text = "DWG: the linked drawing is read directly - no DXF export needed.  DXF / CSV also accepted."
            };
            table.Controls.Add(hint, 0, 8);
            table.SetColumnSpan(hint, 3);

            Panel wrapper = new Panel { Dock = DockStyle.Fill };
            wrapper.Controls.Add(table);
            return wrapper;
        }

        private void AddRow(TableLayoutPanel table, int row, string caption, Control input, Control extra)
        {
            if (!string.IsNullOrEmpty(caption))
            {
                table.Controls.Add(new Label
                {
                    Text = caption,
                    TextAlign = ContentAlignment.MiddleLeft,
                    Dock = DockStyle.Fill,
                    Margin = new Padding(0, 2, 8, 2)
                }, 0, row);
            }
            input.Margin = new Padding(0, 2, 8, 2);
            if (input.Dock == DockStyle.None)
            {
                input.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            }
            table.Controls.Add(input, 1, row);
            if (extra != null)
            {
                extra.Margin = new Padding(0, 2, 0, 2);
                table.Controls.Add(extra, 2, row);
            }
        }

        private Panel BuildButtons()
        {
            Panel panel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 6, 12, 8) };

            Button test = MakeButton("Test", RunTest);
            test.Width = 110;

            Button resetMemory = MakeButton("Reset memory", ResetLearningMemory);
            resetMemory.Width = 120;

            Button okButton = MakeButton("Save and preview", Save);
            okButton.Width = 150;

            Button cancel = MakeButton("Cancel", delegate(object s, EventArgs e)
            {
                DialogResult = DialogResult.Cancel;
                Close();
            });
            cancel.Width = 90;

            FlowLayoutPanel right = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                AutoSize = true
            };
            right.Controls.Add(okButton);
            right.Controls.Add(cancel);

            FlowLayoutPanel left = new FlowLayoutPanel
            {
                Dock = DockStyle.Left,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                AutoSize = true
            };
            left.Controls.Add(test);
            left.Controls.Add(resetMemory);

            panel.Controls.Add(right);
            panel.Controls.Add(left);
            return panel;
        }

        private void ResetLearningMemory(object sender, EventArgs e)
        {
            string summary = LearningStore.Summarize(LearningStore.Load());
            if (string.IsNullOrEmpty(summary))
            {
                MessageBox.Show(this, "No learning memory has been recorded yet (" + LearningStore.DefaultPath + ").",
                    "FlowTrace - learning memory", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            DialogResult answer = MessageBox.Show(
                this,
                "Clear your local learning memory (" + summary + ")?\n\nFile: " + LearningStore.DefaultPath,
                "FlowTrace - reset learning memory",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (answer == DialogResult.Yes)
            {
                LearningStore.Reset();
                MessageBox.Show(this, "Learning memory cleared.", "FlowTrace - learning memory",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private static Button MakeButton(string text, EventHandler onClick)
        {
            Button button = new Button { Text = text, Height = 28, Width = 110 };
            button.Click += onClick;
            return button;
        }

        private static ComboBox MakeCombo(string[] items, string selected)
        {
            ComboBox combo = new ComboBox
            {
                Dock = DockStyle.Fill,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            combo.Items.AddRange(items);
            string value = (selected ?? "auto").Trim().ToLowerInvariant();
            int index = combo.Items.IndexOf(value);
            combo.SelectedIndex = index >= 0 ? index : 0;
            return combo;
        }

        private static NumericUpDown MakeNumeric(double min, double max, decimal value, decimal step, string suffix)
        {
            NumericUpDown numeric = new NumericUpDown
            {
                Dock = DockStyle.Fill,
                Minimum = (decimal)min,
                Maximum = (decimal)max,
                Increment = step,
                DecimalPlaces = 0,
                TextAlign = HorizontalAlignment.Right
            };
            numeric.Value = Math.Min(Math.Max(value, (decimal)min), (decimal)max);
            return numeric;
        }

        private void UpdateEnabledState()
        {
            bool enabled = _enabled.Checked;
            foreach (Control control in new Control[] { _sourcePath, _sourceKind, _units, _alignment, _maxDistance, _maxLeader, _overrideExisting, _allowAmbiguous })
            {
                control.Enabled = enabled;
            }
        }

        private void Browse(object sender, EventArgs e)
        {
            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Title = "Size tag source (DWG, DXF or CSV)";
                dialog.Filter = "AutoCAD drawing (*.dwg)|*.dwg|Drawing exchange (*.dxf)|*.dxf|Labels CSV (*.csv)|*.csv|All files (*.*)|*.*";
                if (!string.IsNullOrWhiteSpace(_sourcePath.Text) && File.Exists(_sourcePath.Text))
                {
                    try
                    {
                        dialog.InitialDirectory = Path.GetDirectoryName(_sourcePath.Text);
                    }
                    catch (Exception)
                    {
                        // ignore an unusable starting folder
                    }
                }
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    _sourcePath.Text = dialog.FileName;
                }
            }
        }

        private void UseLink(object sender, EventArgs e)
        {
            List<string> candidates = LabelSource.Candidates(_scan);
            string first = null;
            foreach (string candidate in candidates)
            {
                if (candidate.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase)
                    || candidate.EndsWith(".dxf", StringComparison.OrdinalIgnoreCase)
                    || candidate.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
                {
                    first = candidate;
                    break;
                }
            }

            if (first == null)
            {
                MessageBox.Show(this,
                    "No linked DWG, DXF or CSV was found for this project.\r\n\r\n"
                    + "Link the DWG in Revit (or Browse to the drawing file) and try again.",
                    "FlowTrace - size tags",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            _sourcePath.Text = first;
            string kind = first.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase) ? "dwg"
                : first.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ? "csv" : "dxf";
            _sourceKind.SelectedIndex = Math.Max(0, _sourceKind.Items.IndexOf(kind));
            _status.Text = "Using " + Path.GetFileName(first);
        }

        private void RunTest(object sender, EventArgs e)
        {
            try
            {
                Cursor = Cursors.WaitCursor;
                _status.Text = "Testing - tracing the CAD and reading the tags...";
                Application.DoEvents();

                FlowTraceConfig trial = Config.Clone();
                ApplyFormTo(trial);
                if (trial.Tags.Enabled && string.IsNullOrWhiteSpace(trial.Tags.SourceFile))
                {
                    trial.Tags.SourceFile = "";
                }

                TagMatchSummary summary;
                TraceOutcome trace = TraceEngine.RunWithTags(_doc, _scan, trial, out summary);

                StringBuilder text = new StringBuilder();
                if (summary == null)
                {
                    text.AppendLine("Size tags are switched off; sizes come from layer rules only.");
                }
                else if (!summary.HasSource)
                {
                    text.AppendLine("No tag file: " + firstNote(summary));
                }
                else
                {
                    text.AppendLine("File:      " + summary.SourceFile);
                    text.AppendLine("Type:      " + summary.Kind + ", units " + summary.Units
                        + ", placement " + (string.IsNullOrEmpty(summary.Alignment) ? "-" : summary.Alignment));
                    text.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "Labels:    {0} read, {1} with a size", summary.LabelsRead, summary.LabelsWithSize));
                    text.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "Applied:   {0} ({1:0}%)", summary.Applied, summary.MatchRate * 100));
                    if (summary.Applied == 0 && summary.LabelsWithSize > 0)
                    {
                        text.AppendLine("           (no traced run to place them on yet - the file and the tag text are readable)");
                    }
                    text.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "Skipped:   {0} ambiguous, {1} unmatched, {2} conflict(s)",
                        summary.Ambiguous, summary.Unmatched, summary.Conflicts));
                    text.AppendLine();
                    foreach (string note in summary.Notes)
                    {
                        text.AppendLine("- " + note);
                    }
                }

                int withSize = 0;
                int withoutSize = 0;
                foreach (FlowTrace.Core.Model.CadSegment segment in trace.Segments)
                {
                    if (segment.HasSize)
                    {
                        withSize++;
                    }
                    else
                    {
                        withoutSize++;
                    }
                }
                text.AppendLine();
                text.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "After the tags: {0} run(s) have a size, {1} stay flagged as unknown.", withSize, withoutSize));
                if (summary != null && summary.SystemsFromTag > 0)
                {
                    text.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "Systems from tag text: {0} run(s) - e.g. 'SAD 450 x 200', 'CHWP 400 dia', 'DN150 CHWS'.",
                        summary.SystemsFromTag));
                }
                if (summary != null && summary.MatchedByLeaderArrow > 0)
                {
                    text.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "Matched via leader arrow tips: {0} run(s) (MLEADER / LEADER / dogleg polyline).",
                        summary.MatchedByLeaderArrow));
                }
                if (summary != null && summary.SemanticsEnriched > 0)
                {
                    text.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "DWG line semantics attached (linetype/color): {0} run(s).",
                        summary.SemanticsEnriched));
                }
                if (summary != null && (summary.ConcentricElbows > 0 || summary.DuctReducers > 0 || summary.HvacBlocksMatched > 0))
                {
                    text.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "MEP topology: {0} concentric elbow(s), {1} reducer(s), {2} HVAC block hit(s).",
                        summary.ConcentricElbows, summary.DuctReducers, summary.HvacBlocksMatched));
                }
                if (summary != null && (summary.DoorLeavesRejected > 0 || summary.ColumnStubsFlagged > 0))
                {
                    text.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "Anti-wall filters: {0} door leaf(s), {1} column stub(s) flagged.",
                        summary.DoorLeavesRejected, summary.ColumnStubsFlagged));
                }
                if (summary != null && summary.GlobalSwapsResolved > 0)
                {
                    text.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "Global matcher: {0} crowded-corridor swap(s) resolved.",
                        summary.GlobalSwapsResolved));
                }
                string memSummary = LearningStore.Summarize(LearningStore.Load());
                if (!string.IsNullOrEmpty(memSummary))
                {
                    text.AppendLine("Learning memory: " + memSummary + ".");
                }
                if (summary != null && (summary.LearnedMemoryHits > 0 || summary.StyleCalibrationHits > 0))
                {
                    text.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "Applied: {0} run(s) from memory, {1} from drawing style.",
                        summary.LearnedMemoryHits, summary.StyleCalibrationHits));
                }
                if (summary != null && summary.Propagated > 0)
                {
                    text.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "Propagated onto {0} connected untagged run(s).",
                        summary.Propagated));
                }
                if (summary != null && (summary.UntaggedPairsDropped > 0 || summary.UntaggedLinesDropped > 0))
                {
                    text.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "Background skipped: {0} untagged paired run(s), {1} untagged line(s).",
                        summary.UntaggedPairsDropped, summary.UntaggedLinesDropped));
                }

                _result.Text = text.ToString();
                _status.Text = summary == null || !summary.HasSource
                    ? "No tags applied."
                    : string.Format(CultureInfo.InvariantCulture, "{0} of {1} tag(s) applied.", summary.Applied, summary.LabelsWithSize);
            }
            catch (Exception ex)
            {
                Log.Error("Tag test failed", ex);
                _result.Text = "Test failed: " + ex.Message;
                _status.Text = "Test failed.";
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        private static string firstNote(TagMatchSummary summary)
        {
            return summary.Notes.Count > 0 ? summary.Notes[0] : "no label source configured.";
        }

        private void Save(object sender, EventArgs e)
        {
            ApplyFormTo(Config);
            if (Config.Tags.Enabled && !string.IsNullOrWhiteSpace(Config.Tags.SourceFile)
                && !File.Exists(Config.Tags.SourceFile))
            {
                MessageBox.Show(this,
                    "The tag file does not exist:\r\n" + Config.Tags.SourceFile
                    + "\r\n\r\nFix the path, or clear it to let FlowTrace find the file automatically.",
                    "FlowTrace - size tags",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }
            DialogResult = DialogResult.OK;
            Close();
        }

        private void ApplyFormTo(FlowTraceConfig config)
        {
            TagsOptions tags = config.Tags;
            tags.Enabled = _enabled.Checked;
            tags.SourceFile = (_sourcePath.Text ?? "").Trim();
            tags.SourceKind = _sourceKind.SelectedItem as string ?? "auto";
            tags.LabelUnits = _units.SelectedItem as string ?? "auto";
            tags.Alignment = _alignment.SelectedItem as string ?? "auto";
            tags.MaxDistanceMm = (double)_maxDistance.Value;
            tags.MaxLeaderMm = (double)_maxLeader.Value;
            tags.OverrideExisting = _overrideExisting.Checked;
            tags.AllowAmbiguous = _allowAmbiguous.Checked;
            tags.Clamp();
        }
    }
}
