using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Interaction logic for ProgramSelectionDialog.xaml
    /// Uses ProgramScanner to discover and present executable selection options
    /// </summary>
    public partial class ProgramSelectionDialog : Window
    {
        #region Private Fields
        
        private List<ProgramScanner.ProgramInfo> _allPrograms = new();
        private List<ProgramScanner.ProgramInfo> _filteredPrograms = new();
        private List<CheckBox> _programCheckBoxes = new();
        
        public List<string> SelectedPrograms { get; private set; } = new();
        public bool DialogResult { get; private set; } = false;
        
        #endregion
        
        #region Constructor and Initialization
        
        public ProgramSelectionDialog()
        {
            InitializeComponent();
            
            // Initialize the dialog
            InitializeAsync();
        }
        
        private async void InitializeAsync()
        {
            try
            {
                // Start with common programs for immediate UI population
                StatusLabel.Text = "Loading common programs...";
                var commonPrograms = await ProgramScanner.GetCommonProgramsAsync();
                
                _allPrograms.AddRange(commonPrograms);
                _filteredPrograms = _allPrograms.ToList();
                PopulateProgramsList();
                
                StatusLabel.Text = "Scanning for additional programs...";
                
                // Then do full scan in background with progress
                var progress = new Progress<ScanProgress>(UpdateProgress);
                var allPrograms = await ProgramScanner.ScanForProgramsAsync(progress, 500);
                
                // Merge results (avoid duplicates)
                foreach (var program in allPrograms)
                {
                    if (!_allPrograms.Any(p => p.Path.Equals(program.Path, StringComparison.OrdinalIgnoreCase)))
                    {
                        _allPrograms.Add(program);
                    }
                }
                
                // Refresh the display
                _filteredPrograms = _allPrograms.ToList();
                PopulateProgramsList();
                
                // Hide progress bar
                ProgressGrid.Visibility = Visibility.Collapsed;
                StatusLabel.Text = $"Found {_allPrograms.Count} programs";
            }
            catch (Exception ex)
            {
                StatusLabel.Text = "Error scanning programs";
                MessageBox.Show($"Error scanning for programs: {ex.Message}", "Scan Error", 
                              MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        
        #endregion
        
        #region Progress and UI Updates
        
        private void UpdateProgress(ScanProgress progress)
        {
            Dispatcher.Invoke(() =>
            {
                if (progress.IsComplete)
                {
                    ScanProgressBar.Value = 100;
                    ProgressText.Text = $"Scan complete - {progress.FoundPrograms} programs found";
                }
                else
                {
                    ScanProgressBar.Value = progress.Progress * 100;
                    ProgressText.Text = $"Scanning {System.IO.Path.GetFileName(progress.CurrentDirectory)}... ({progress.FoundPrograms} found)";
                }
            });
        }
        
        private void PopulateProgramsList()
        {
            ProgramsPanel.Children.Clear();
            _programCheckBoxes.Clear();
            
            foreach (var program in _filteredPrograms.OrderBy(p => p.Name))
            {
                var checkBox = CreateProgramCheckBox(program);
                ProgramsPanel.Children.Add(checkBox);
                _programCheckBoxes.Add(checkBox);
            }
            
            UpdateSelectionCount();
        }
        
        private CheckBox CreateProgramCheckBox(ProgramScanner.ProgramInfo program)
        {
            var checkBox = new CheckBox
            {
                Tag = program,
                Margin = new Thickness(0, 0, 0, 8),
                FontSize = 14
            };
            
            // Create content with program info
            var stackPanel = new StackPanel { Orientation = Orientation.Vertical };
            
            // Program name
            var nameBlock = new TextBlock
            {
                Text = program.Name,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x2C, 0x5F, 0x5F))
            };
            stackPanel.Children.Add(nameBlock);
            
            // Program details (path, version, publisher)
            var detailsText = $"{program.Path}";
            if (!string.IsNullOrEmpty(program.Version) && program.Version != "Unknown")
            {
                detailsText += $" • v{program.Version}";
            }
            if (!string.IsNullOrEmpty(program.Publisher) && program.Publisher != "Unknown")
            {
                detailsText += $" • {program.Publisher}";
            }
            
            var detailsBlock = new TextBlock
            {
                Text = detailsText,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(0x7F, 0x8C, 0x8D)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            };
            stackPanel.Children.Add(detailsBlock);
            
            checkBox.Content = stackPanel;
            checkBox.Checked += (s, e) => UpdateSelectionCount();
            checkBox.Unchecked += (s, e) => UpdateSelectionCount();
            
            return checkBox;
        }
        
        private void UpdateSelectionCount()
        {
            var selectedCount = _programCheckBoxes.Count(cb => cb.IsChecked == true);
            SelectionCountText.Text = $"{selectedCount} programs selected";
        }
        
        #endregion
        
        #region Search Functionality
        
        private void SearchTextBox_GotFocus(object sender, RoutedEventArgs e)
        {
            var textBox = sender as TextBox;
            if (textBox?.Text == "Search programs...")
            {
                textBox.Text = "";
                textBox.Foreground = new SolidColorBrush(Colors.Black);
            }
        }
        
        private void SearchTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            var textBox = sender as TextBox;
            if (string.IsNullOrWhiteSpace(textBox?.Text))
            {
                textBox.Text = "Search programs...";
                textBox.Foreground = new SolidColorBrush(Color.FromRgb(0x99, 0x99, 0x99));
            }
        }
        
        private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            var textBox = sender as TextBox;
            if (textBox == null || textBox.Text == "Search programs...")
                return;
                
            var searchTerm = textBox.Text.ToLowerInvariant();
            
            if (string.IsNullOrWhiteSpace(searchTerm))
            {
                _filteredPrograms = _allPrograms.ToList();
            }
            else
            {
                _filteredPrograms = _allPrograms.Where(p =>
                    p.Name.ToLowerInvariant().Contains(searchTerm) ||
                    p.Path.ToLowerInvariant().Contains(searchTerm) ||
                    p.Publisher.ToLowerInvariant().Contains(searchTerm) ||
                    p.Description.ToLowerInvariant().Contains(searchTerm)
                ).ToList();
            }
            
            PopulateProgramsList();
        }
        
        #endregion
        
        #region Event Handlers
        
        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                this.DragMove();
        }
        
        private void CloseWindow_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            this.Close();
        }
        
        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            this.Close();
        }
        
        private void SelectAll_Click(object sender, RoutedEventArgs e)
        {
            var button = sender as Button;
            bool selectAll = button?.Content.ToString() == "Select All";
            
            foreach (var checkBox in _programCheckBoxes)
            {
                checkBox.IsChecked = selectAll;
            }
            
            button.Content = selectAll ? "Deselect All" : "Select All";
            UpdateSelectionCount();
        }
        
        private void OK_Click(object sender, RoutedEventArgs e)
        {
            // Collect selected programs
            SelectedPrograms = _programCheckBoxes
                .Where(cb => cb.IsChecked == true)
                .Select(cb => ((ProgramScanner.ProgramInfo)cb.Tag).Path)
                .ToList();
            
            DialogResult = true;
            this.Close();
        }
        
        #endregion
    }
}
