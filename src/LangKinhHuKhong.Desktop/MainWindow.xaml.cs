using System.Windows;
using System.Windows.Media;
using LangKinhHuKhong.Desktop.ViewModels;
using Microsoft.Win32;

namespace LangKinhHuKhong.Desktop;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = new MainViewModel();
        DataContext = _viewModel;
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void DropZone_DragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            DropZoneBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#10B981"));
            DropZoneBorder.BorderThickness = new Thickness(2.5);
        }
    }

    private void DropZone_DragLeave(object sender, DragEventArgs e)
    {
        DropZoneBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#38BDF8"));
        DropZoneBorder.BorderThickness = new Thickness(1.5);
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        DropZoneBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#38BDF8"));
        DropZoneBorder.BorderThickness = new Thickness(1.5);

        if (!_viewModel.IsNotBusy)
            return;

        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] droppedPaths)
        {
            await _viewModel.AddDroppedPathsAsync(droppedPaths);
        }
    }

    private async void BtnBrowseFiles_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Chọn một hoặc nhiều file chương tiếng Trung",
            Filter = "Tệp văn bản (*.txt;*.md)|*.txt;*.md|Tất cả tệp (*.*)|*.*",
            Multiselect = true
        };

        if (dlg.ShowDialog(this) == true)
        {
            await _viewModel.AddDroppedPathsAsync(dlg.FileNames);
        }
    }

    private async void BtnBrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Chọn thư mục chứa hàng loạt file chương"
        };

        if (dlg.ShowDialog(this) == true)
        {
            await _viewModel.AddDroppedPathsAsync([dlg.FolderName]);
        }
    }

    private void BtnBrowseDna_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Chọn (hoặc nhập tên mới để tự phân tích) File Style Truyện (DNA .md)",
            Filter = "Markdown Style DNA (*.md;*.txt)|*.md;*.txt|Tất cả tệp (*.*)|*.*",
            CheckFileExists = false
        };

        if (dlg.ShowDialog(this) == true)
        {
            _viewModel.DnaFilePath = dlg.FileName;
        }
    }

    private void BtnBrowseCharacters_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Chọn (hoặc nhập tên tạo mới) File Danh sách Tên Nhân Vật (.md)",
            Filter = "Markdown Nhân vật (*.md;*.txt)|*.md;*.txt|Tất cả tệp (*.*)|*.*",
            CheckFileExists = false
        };

        if (dlg.ShowDialog(this) == true)
        {
            _viewModel.CharacterRegistryFilePath = dlg.FileName;
        }
    }

    private void BtnBrowseStoryline_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Chọn (hoặc nhập tên tạo mới) File Hồ sơ Mạch Truyện (.md)",
            Filter = "Markdown Mạch truyện (*.md;*.txt)|*.md;*.txt|Tất cả tệp (*.*)|*.*",
            CheckFileExists = false
        };

        if (dlg.ShowDialog(this) == true)
        {
            _viewModel.StorylineFilePath = dlg.FileName;
        }
    }
}
