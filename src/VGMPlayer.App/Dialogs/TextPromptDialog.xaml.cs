using System.Windows;
using VGMPlayer.Core;

namespace VGMPlayer.App.Dialogs;

public partial class TextPromptDialog : Window
{
    public string Value => InputBox.Text.Trim();

    public TextPromptDialog(string title, string prompt, string defaultValue = "")
    {
        InitializeComponent();
        Title = title;
        PromptText.Text = prompt;
        InputBox.Text = defaultValue;
        Loaded += (_, _) =>
        {
            InputBox.Focus();
            InputBox.SelectAll();
        };
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(InputBox.Text))
        {
            MessageBox.Show(this, AppLanguage.T("値を入力してください。", "Please enter a value."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        DialogResult = true;
    }
}
