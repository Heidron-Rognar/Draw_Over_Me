using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Windows.Forms;
using FlowTrace.Core.Cad;
using FlowTrace.Core.Config;
using FlowTrace.Core.Model;

namespace FlowTrace.Ui
{
    /// <summary>
    /// The one screen that matters: every CAD layer found, and what FlowTrace should do with it.
    /// Saving here writes exact-match rules so the mapping is stable and reviewable in JSON.
    /// </summary>
    public sealed class MappingForm : Form
    {
        private readonly ScanResult _scan;
        private readonly FlowTraceConfig _original;
        private readonly DataGridView _grid;
        private readonly NumericUpDown _minPairWidth;
        private readonly NumericUpDown _maxPairWidth;
        private readonly NumericUpDown _snapTolerance;
        private readonly NumericUpDown _minRunLength;
        private readonly NumericUpDown _ductAspectRatio;
        private readonly ComboBox _unknownSizePolicy;
        private readonly ComboBox _buildSelection;
        private readonly ComboBox _systemDetection;
        private readonly ComboBox _workflowMode;
        private readonly ComboBox _propagateTags;
        private readonly ComboBox _requireTagOrRule;
        private readonly TextBox _levelOverride;
        private readonly Label _summary;

        public MappingForm(ScanResult scan, FlowTraceConfig config)
        {
            _scan = scan;
            _original = config;
            Config = config;

            Text = "FlowTrace - CAD layer mapping (optional fallback)";
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1020, 720);
            MinimumSize = new Size(860, 600);
            Font = new Font("Segoe UI", 9F);
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;

            _grid = BuildGrid();

            Panel settings = BuildSettings(out _minPairWidth, out _maxPairWidth, out _snapTolerance, out _minRunLength,
                out _unknownSizePolicy, out _buildSelection, out _systemDetection, out _workflowMode,
                out _propagateTags, out _requireTagOrRule, out _levelOverride, out _ductAspectRatio);

            _summary = new Label
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(12, 8, 12, 4),
                Text = "Loading layers..."
            };

            Panel buttons = BuildButtons();

            // Deterministic layout: header, grid, settings, buttons - independent of z-order rules.
            TableLayoutPanel layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4
            };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46F));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 198F));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 58F));
            layout.Controls.Add(_summary, 0, 0);
            layout.Controls.Add(_grid, 0, 1);
            layout.Controls.Add(settings, 0, 2);
            layout.Controls.Add(buttons, 0, 3);
            Controls.Add(layout);

            Load += delegate { Populate(); };
        }

        /// <summary>Config as edited. Only valid after OK.</summary>
        public FlowTraceConfig Config { get; private set; }

        private DataGridView BuildGrid()
        {
            DataGridView grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AutoGenerateColumns = false,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.CellSelect,
                MultiSelect = false,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.None,
                EditMode = DataGridViewEditMode.EditOnEnter
            };

            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "layer",
                HeaderText = "CAD layer",
                ReadOnly = true,
                Width = 300,
                SortMode = DataGridViewColumnSortMode.Automatic
            });
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "curves",
                HeaderText = "Curves",
                ReadOnly = true,
                Width = 70
            });
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "runs",
                HeaderText = "Runs",
                ReadOnly = true,
                Width = 60
            });

            DataGridViewComboBoxColumn system = new DataGridViewComboBoxColumn
            {
                Name = "system",
                HeaderText = "Trace as",
                Width = 160,
                FlatStyle = FlatStyle.Flat,
                DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton
            };
            foreach (TraceSystem traceSystem in TraceSystems.All)
            {
                system.Items.Add(TraceSystems.ToKey(traceSystem));
            }
            system.Items.Add(TraceSystems.UnknownKey);
            grid.Columns.Add(system);

            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "size",
                HeaderText = "Fixed size (optional)",
                Width = 150
            });
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "matched",
                HeaderText = "Matched by rule",
                ReadOnly = true,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill
            });

            grid.DataError += delegate(object sender, DataGridViewDataErrorEventArgs args)
            {
                // A stray value in a combo cell must not crash the window.
                args.ThrowException = false;
            };

            return grid;
        }

        private Panel BuildSettings(
            out NumericUpDown minPairWidth,
            out NumericUpDown maxPairWidth,
            out NumericUpDown snapTolerance,
            out NumericUpDown minRunLength,
            out ComboBox unknownSizePolicy,
            out ComboBox buildSelection,
            out ComboBox systemDetection,
            out ComboBox workflowMode,
            out ComboBox propagateTags,
            out ComboBox requireTagOrRule,
            out TextBox levelOverride,
            out NumericUpDown ductAspectRatio)
        {
            Panel panel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 4, 12, 8) };

            Label heading = new Label
            {
                Text = "Detection settings",
                Font = new Font("Segoe UI", 9F, FontStyle.Bold),
                Location = new Point(12, 2),
                AutoSize = true
            };
            panel.Controls.Add(heading);

            // 4 columns x 2 rows of label/control pairs, plus the system-detection switch on its own
            // row. Spacing is generous on purpose: the earlier single strip overlapped itself as soon
            // as a seventh field appeared.
            const int col1 = 12, col2 = 230, col3 = 448, col4 = 666;
            const int row1Label = 26, row1Control = 44, row2Label = 84, row2Control = 102;
            const int row3Label = 142, row3Control = 160;

            minPairWidth = MakeNumeric(20, 2000, (decimal)_original.Tolerances.MinPairWidthMm, new Point(col1, row1Control));
            maxPairWidth = MakeNumeric(100, 6000, (decimal)_original.Tolerances.MaxPairWidthMm, new Point(col2, row1Control));
            snapTolerance = MakeNumeric(0, 200, (decimal)_original.Tolerances.SnapToleranceMm, new Point(col3, row1Control));
            minRunLength = MakeNumeric(0, 5000, (decimal)_original.Tolerances.MinSegmentLengthMm, new Point(col4, row1Control));

            unknownSizePolicy = MakeCombo(new[] { "skip", "default-with-flag" }, _original.Policies.UnknownSizePolicy, new Point(col1, row2Control));
            buildSelection = MakeCombo(new[] { "all-resolved", "approved-only" }, _original.Policies.BuildSelection, new Point(col2, row2Control));

            ductAspectRatio = MakeNumeric(0, 10, (decimal)_original.Geometry.DuctAspectRatio, new Point(col3, row2Control));
            ductAspectRatio.DecimalPlaces = 1;
            ductAspectRatio.Increment = 0.5m;
            ductAspectRatio.Width = 110;
            // Set the value again now that decimals are allowed, otherwise 1.5 shows as 2.
            ductAspectRatio.Value = Math.Min(10m, Math.Max(0m, (decimal)_original.Geometry.DuctAspectRatio));

            levelOverride = new TextBox
            {
                Location = new Point(col4, row2Control),
                Width = 150,
                Text = _original.Geometry.LevelName ?? ""
            };

            workflowMode = MakeCombo(
                new[] { "tags first (draw over tagged runs)", "geometry + tags first", "layer rules first" },
                WorkflowModeText(_original),
                new Point(col1, row3Control));
            workflowMode.Width = 262;

            systemDetection = MakeCombo(new[] { "on", "off" }, DetectionOn ? "on" : "off", new Point(col2, row3Control));
            systemDetection.Width = 110;

            propagateTags = MakeCombo(
                new[] { "on", "off" },
                (_original.Detection == null || _original.Detection.PropagateTagsAlongRuns) ? "on" : "off",
                new Point(col3, row3Control));
            propagateTags.Width = 110;

            requireTagOrRule = MakeCombo(
                new[] { "on", "off" },
                (_original.Detection == null || _original.Detection.RequireTagOrRule) ? "on" : "off",
                new Point(col4, row3Control));
            requireTagOrRule.Width = 110;

            panel.Controls.Add(MakeLabel("Min paired width (mm)", new Point(col1, row1Label)));
            panel.Controls.Add(minPairWidth);
            panel.Controls.Add(MakeLabel("Max paired width (mm)", new Point(col2, row1Label)));
            panel.Controls.Add(maxPairWidth);
            panel.Controls.Add(MakeLabel("Snap tolerance (mm)", new Point(col3, row1Label)));
            panel.Controls.Add(snapTolerance);
            panel.Controls.Add(MakeLabel("Min run length (mm)", new Point(col4, row1Label)));
            panel.Controls.Add(minRunLength);

            panel.Controls.Add(MakeLabel("Unknown size", new Point(col1, row2Label)));
            panel.Controls.Add(unknownSizePolicy);
            panel.Controls.Add(MakeLabel("Build selection", new Point(col2, row2Label)));
            panel.Controls.Add(buildSelection);
            panel.Controls.Add(MakeLabel("Duct aspect ratio w:h (0 = off)", new Point(col3, row2Label)));
            panel.Controls.Add(ductAspectRatio);
            panel.Controls.Add(MakeLabel("Force level (optional)", new Point(col4, row2Label)));
            panel.Controls.Add(levelOverride);

            panel.Controls.Add(MakeLabel("Workflow", new Point(col1, row3Label)));
            panel.Controls.Add(workflowMode);
            panel.Controls.Add(MakeLabel("Auto-detect systems", new Point(col2, row3Label)));
            panel.Controls.Add(systemDetection);
            panel.Controls.Add(MakeLabel("Propagate tags on runs", new Point(col3, row3Label)));
            panel.Controls.Add(propagateTags);
            panel.Controls.Add(MakeLabel("Skip untagged background", new Point(col4, row3Label)));
            panel.Controls.Add(requireTagOrRule);

            return panel;
        }

        private Panel BuildButtons()
        {
            Panel panel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 6, 12, 6) };

            Button save = new Button { Text = "Save mapping", DialogResult = DialogResult.OK, Width = 130, Dock = DockStyle.Right };
            Button cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 100, Dock = DockStyle.Right };
            Button openConfig = new Button { Text = "Open config file", Width = 130, Dock = DockStyle.Left };
            Button guess = new Button { Text = "Auto-guess unmapped", Width = 165, Dock = DockStyle.Left };

            save.Click += delegate
            {
                try
                {
                    Config = BuildConfig();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, ex.Message, "FlowTrace", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    DialogResult = DialogResult.None;
                }
            };
            cancel.Click += delegate { Config = _original; };
            openConfig.Click += delegate { OpenConfigFile(); };
            guess.Click += delegate { AutoGuess(); };

            panel.Controls.Add(cancel);
            panel.Controls.Add(save);
            panel.Controls.Add(openConfig);
            panel.Controls.Add(new Panel { Width = 8, Dock = DockStyle.Left });
            panel.Controls.Add(guess);

            AcceptButton = save;
            CancelButton = cancel;
            return panel;
        }

        private static NumericUpDown MakeNumeric(decimal min, decimal max, decimal value, Point location)
        {
            NumericUpDown control = new NumericUpDown
            {
                Minimum = min,
                Maximum = max,
                Value = Math.Min(max, Math.Max(min, value)),
                Location = location,
                Width = 110,
                Increment = 5
            };
            return control;
        }

        private static ComboBox MakeCombo(string[] items, string selected, Point location)
        {
            ComboBox combo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = location,
                Width = 150
            };
            combo.Items.AddRange(items);
            int index = Array.FindIndex(items, i => string.Equals(i, selected, StringComparison.OrdinalIgnoreCase));
            combo.SelectedIndex = index >= 0 ? index : 0;
            return combo;
        }

        private static Label MakeLabel(string text, Point location)
        {
            return new Label
            {
                Text = text,
                Location = new Point(location.X, Math.Max(0, location.Y - 16)),
                AutoSize = true,
                ForeColor = Color.DimGray
            };
        }

        private void Populate()
        {
            _grid.Rows.Clear();
            if (_scan == null || _scan.Layers == null)
            {
                _summary.Text = "Nothing scanned yet.";
                return;
            }

            foreach (LayerStat layer in _scan.Layers)
            {
                string systemKey = string.IsNullOrEmpty(layer.System) ? TraceSystems.UnknownKey : layer.System;
                TraceSystem guess = TraceSystem.Unknown;
                string matchedBy = layer.MatchedBy ?? "";
                if (!TraceSystems.IsTraceable(TraceSystems.Parse(systemKey)) && !layer.Ignored
                    && DetectionOn && SystemDetector.TryFromLayerName(layer.Name, out guess)
                    && TraceSystems.IsTraceable(guess))
                {
                    // Shown as a suggestion, not saved: only the layers you confirm become rules.
                    systemKey = TraceSystems.ToKey(guess);
                    matchedBy = "guess: layer name";
                }
                int index = _grid.Rows.Add(layer.Name, layer.Curves, layer.SegmentsProduced, systemKey, "", matchedBy);
                DataGridViewRow row = _grid.Rows[index];
                if (matchedBy == SystemDetector.GuessedMatchedBy)
                {
                    // Remember the suggestion so Save does not turn it into a rule by itself.
                    row.Tag = systemKey;
                }
                if (!TraceSystems.IsTraceable(TraceSystems.Parse(systemKey)))
                {
                    row.DefaultCellStyle.ForeColor = Color.FromArgb(180, 90, 20);
                }
                else if (matchedBy.StartsWith("guess", StringComparison.OrdinalIgnoreCase))
                {
                    row.DefaultCellStyle.ForeColor = Color.FromArgb(180, 120, 20);
                }
                if (layer.Ignored)
                {
                    row.DefaultCellStyle.ForeColor = Color.Gray;
                }
            }

            int unmapped = 0;
            foreach (LayerStat layer in _scan.Layers)
            {
                if (!TraceSystems.IsTraceable(TraceSystems.Parse(layer.System)) && !layer.Ignored)
                {
                    unmapped++;
                }
            }

            string workflow = WorkflowModeText(_original);
            _summary.Text = string.Format(
                CultureInfo.InvariantCulture,
                string.Equals(workflow, "tags first (draw over tagged runs)", StringComparison.OrdinalIgnoreCase)
                    ? "{0}   |   Tags first: only geometry named by a drawing tag (SAD 450x200, CHWP, CHWS...) is drawn over; map layers only as a fallback for untagged drawings."
                    : string.Equals(workflow, "geometry + tags first", StringComparison.OrdinalIgnoreCase)
                        ? "{0}   |   Optional fallback: geometry + tags run first; map layers only to override or ignore specific layers."
                        : "{0}   |   {1} layer(s) need a decision. Map them to Duct / CHW, or set them to ignore.",
                _scan.SummaryLine, unmapped);
        }

        private bool DetectionOn
        {
            get { return _original.Detection == null || _original.Detection.Enabled; }
        }

        private static string WorkflowModeText(FlowTraceConfig config)
        {
            if (config == null || config.Detection == null || config.Detection.GeometryFirst)
            {
                bool anchored = config == null || config.Detection == null || config.Detection.TagAnchored;
                return anchored ? "tags first (draw over tagged runs)" : "geometry + tags first";
            }
            return "layer rules first";
        }

        private void AutoGuess()
        {
            int guessed = 0;
            foreach (DataGridViewRow row in _grid.Rows)
            {
                string current = Convert.ToString(row.Cells["system"].Value, CultureInfo.InvariantCulture);
                if (!string.Equals(current, TraceSystems.UnknownKey, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                string layer = Convert.ToString(row.Cells["layer"].Value, CultureInfo.InvariantCulture) ?? "";
                TraceSystem guess;
                if (!SystemDetector.TryFromLayerName(layer, out guess))
                {
                    continue;
                }
                row.Cells["system"].Value = TraceSystems.ToKey(guess);
                row.Cells["matched"].Value = SystemDetector.GuessedMatchedBy;
                row.Tag = null;
                guessed++;
            }
            _summary.Text = guessed == 0
                ? "No layer name looked like a duct or CHW layer. Map them by hand."
                : "Guessed " + guessed + " layer(s). Review the guesses - they are suggestions, not facts.";
        }

        private FlowTraceConfig BuildConfig()
        {
            FlowTraceConfig config = _original.Clone();

            List<LayerRule> rules = new List<LayerRule>();
            HashSet<string> exact = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (DataGridViewRow row in _grid.Rows)
            {
                string layer = Convert.ToString(row.Cells["layer"].Value, CultureInfo.InvariantCulture);
                string system = Convert.ToString(row.Cells["system"].Value, CultureInfo.InvariantCulture);
                string size = Convert.ToString(row.Cells["size"].Value, CultureInfo.InvariantCulture);
                if (string.IsNullOrWhiteSpace(layer))
                {
                    continue;
                }
                if (string.IsNullOrWhiteSpace(system) || string.Equals(system, TraceSystems.UnknownKey, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                string shown = Convert.ToString(row.Cells["matched"].Value, CultureInfo.InvariantCulture) ?? "";
                if (row.Tag is string && string.Equals(Convert.ToString(row.Tag, CultureInfo.InvariantCulture), system, StringComparison.OrdinalIgnoreCase)
                    && shown == SystemDetector.GuessedMatchedBy)
                {
                    // An unconfirmed suggestion (pre-filled from the layer name): leave the layer to
                    // automatic detection at preview time rather than writing a rule for it.
                    continue;
                }
                rules.Add(new LayerRule
                {
                    Match = "exact",
                    Pattern = layer,
                    System = system,
                    Size = (size ?? "").Trim(),
                    Enabled = true,
                    Note = "mapped " + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                });
                exact.Add(layer);
            }

            // Keep the generic rules as a safety net for layers this drawing does not contain.
            foreach (LayerRule rule in _original.Layers)
            {
                if (rule == null || string.IsNullOrWhiteSpace(rule.Pattern))
                {
                    continue;
                }
                if (string.Equals(rule.Match, "exact", StringComparison.OrdinalIgnoreCase) && exact.Contains(rule.Pattern))
                {
                    continue;
                }
                rules.Add(rule);
            }

            config.Layers = rules;
            config.Tolerances.MinPairWidthMm = (double)_minPairWidth.Value;
            config.Tolerances.MaxPairWidthMm = (double)_maxPairWidth.Value;
            config.Tolerances.SnapToleranceMm = (double)_snapTolerance.Value;
            config.Tolerances.MinSegmentLengthMm = (double)_minRunLength.Value;
            config.Policies.UnknownSizePolicy = Convert.ToString(_unknownSizePolicy.SelectedItem, CultureInfo.InvariantCulture);
            config.Policies.BuildSelection = Convert.ToString(_buildSelection.SelectedItem, CultureInfo.InvariantCulture);
            config.Geometry.LevelName = _levelOverride.Text.Trim();
            config.Geometry.DuctAspectRatio = (double)_ductAspectRatio.Value;
            config.Detection.Enabled = string.Equals(Convert.ToString(_systemDetection.SelectedItem, CultureInfo.InvariantCulture), "on", StringComparison.OrdinalIgnoreCase);
            string workflow = Convert.ToString(_workflowMode.SelectedItem, CultureInfo.InvariantCulture) ?? "";
            config.Detection.TagAnchored = string.Equals(workflow, "tags first (draw over tagged runs)", StringComparison.OrdinalIgnoreCase);
            config.Detection.GeometryFirst = !string.Equals(workflow, "layer rules first", StringComparison.OrdinalIgnoreCase);
            config.Detection.PropagateTagsAlongRuns = string.Equals(Convert.ToString(_propagateTags.SelectedItem, CultureInfo.InvariantCulture), "on", StringComparison.OrdinalIgnoreCase);
            config.Detection.RequireTagOrRule = string.Equals(Convert.ToString(_requireTagOrRule.SelectedItem, CultureInfo.InvariantCulture), "on", StringComparison.OrdinalIgnoreCase);
            config.Normalize();
            return config;
        }

        private void OpenConfigFile()
        {
            try
            {
                string path = Path.Combine(Path.GetTempPath(), "flowtrace.config.json");
                File.WriteAllText(path, ConfigStore.Serialize(BuildConfig()));
                Process.Start("notepad.exe", "\"" + path + "\"");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "FlowTrace", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
