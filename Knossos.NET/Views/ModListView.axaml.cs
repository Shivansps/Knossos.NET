using Avalonia;
using Avalonia.Controls;
using Knossos.NET.Classes.Mods;
using Knossos.NET.ViewModels;
using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace Knossos.NET.Views
{
    public partial class ModListView : UserControl
    {
        public static ModListView? Instance;
        private bool filterButtonsGenerated = false;
        private StackPanel? sortPanel;
        private WrapPanel? filterPanel;

        public ModListView()
        {
            InitializeComponent();
            Instance = this;
            AttachButtonUpdate();
        }

        private void AttachButtonUpdate()
        {
            try
            {
                sortPanel = this.FindControl<StackPanel>("SortPanel");
                filterPanel = this.FindControl<WrapPanel>("FilterPanel");
                var filterFlyout = this.FindControl<Button>("FilterFlyout");
                if (filterFlyout != null)
                {
                    filterFlyout.Click += (_, __) =>
                    {
                        if (!filterButtonsGenerated)
                            GenerateFilterButtons();
                        ApplySortButtonsStyle();
                        ApplyFilterButtonsStyle();
                    };
                }

                if (sortPanel != null)
                {
                    foreach (var item in sortPanel.Children)
                    {
                        if (item is Button button)
                        {
                            button.Click += async (_, __) =>
                            {
                                //Change colors when clicked, wait until after the active sort was saved
                                await Task.Delay(100);
                                ApplySortButtonsStyle();
                            };
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "ModListView.AttachButtonUpdate()", ex);
            }
        }

        private void ApplyFilterButtonsStyle()
        {
            try
            {
                if (filterPanel != null && MainViewModel.Instance != null)
                {
                    if (MainViewModel.Instance.tagFilter.Any())
                    {

                        foreach (var item in filterPanel.Children)
                        {
                            if (item is Button button && button.Tag is string tag)
                            {
                                if (MainViewModel.Instance.tagFilter.Contains(tag, StringComparer.OrdinalIgnoreCase))
                                {
                                    button.Classes.Add("Secondary");
                                }
                                else
                                {
                                    button.Classes.Remove("Secondary");
                                }
                            }
                        }
                    }
                    else
                    {
                        foreach (var item in filterPanel.Children)
                        {
                            if (item is Button button)
                                button.Classes.Remove("Secondary");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "ModListView.ApplyFilterButtonsStyle()", ex);
            }
        }

        private void ApplySortButtonsStyle()
        {
            try
            {
                if (sortPanel != null)
                {
                    foreach (var item in sortPanel.Children)
                    {
                        if (item is Button button)
                        {
                            if (button.CommandParameter != null && (string)button.CommandParameter == Knossos.globalSettings.sortType.ToString())
                            {
                                button.Classes.Add("Secondary");
                            }
                            else
                            {
                                button.Classes.Remove("Secondary");
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "ModListView.ApplySortButtonsStyle()", ex);
            }
        }

        public void GenerateFilterButtons()
        {
            try
            {
                filterButtonsGenerated = true;
                var filterPanel = this.FindControl<WrapPanel>("FilterPanel");
                if (filterPanel != null)
                {
                    filterPanel.Children.Clear();
                    foreach (var tag in ModTags.PresetFilters)
                    {
                        TextInfo myTI = new CultureInfo("en-US", false).TextInfo;
                        var displayName = String.Empty;

                        if (Knossos.filterDisplayStrings.ContainsKey(tag.ToLower()))
                        {
                            displayName = Knossos.filterDisplayStrings[tag.ToLower()];
                        } else {
                            displayName = myTI.ToTitleCase(tag.Replace("_", " "));
                        }

                        var button = new Button { Content = displayName, Tag = tag, Width = 150, Margin = new Thickness(2), FontSize = 12 };
                        button.Click += (_, __) =>
                        {
                            //This code runs when the button is clicked
                            if (button.Tag is string selectedTag && this.DataContext is ModListViewModel dt)
                            {
                                if (!button.Classes.Contains("Secondary"))
                                {
                                    dt.ApplyTagFilter(selectedTag);
                                    button.Classes.Add("Secondary");
                                }
                                else
                                {
                                    dt.RemoveTagFilter(selectedTag);
                                    button.Classes.Remove("Secondary");
                                }
                            }
                        };
                        filterPanel.Children.Add(button);
                    }
                }
                else
                {
                    Log.Add(Log.LogSeverity.Error, "ModListView.GenerateFilterButtons()", "Unable to find FilterPanel to generate filter buttons");
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "ModListView.GenerateFilterButtons()", ex);
            }
        }
    }
}
