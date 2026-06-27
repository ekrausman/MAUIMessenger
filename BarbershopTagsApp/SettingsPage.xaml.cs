using BarbershopTagsApp.Services;

namespace BarbershopTagsApp;

public partial class SettingsPage : ContentPage
{
    public SettingsPage()
    {
        InitializeComponent();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        LoadSettings();
    }

    private void LoadSettings()
    {
        SharingNameEntry.Text = UserProfileSettings.GetSharingName();

        var selectedParts = UserProfileSettings.GetPreferredParts().ToHashSet(StringComparer.OrdinalIgnoreCase);
        TenorCheckBox.IsChecked = selectedParts.Contains("Tenor");
        LeadCheckBox.IsChecked = selectedParts.Contains("Lead");
        BariCheckBox.IsChecked = selectedParts.Contains("Bari");
        BassCheckBox.IsChecked = selectedParts.Contains("Bass");
    }

    private async void OnSaveClicked(object? sender, EventArgs e)
    {
        var sharingName = SharingNameEntry.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(sharingName))
        {
            await DisplayAlertAsync("Name required", "Please enter a sharing name.", "OK");
            return;
        }

        var selectedParts = new List<string>();
        if (TenorCheckBox.IsChecked)
        {
            selectedParts.Add("Tenor");
        }

        if (LeadCheckBox.IsChecked)
        {
            selectedParts.Add("Lead");
        }

        if (BariCheckBox.IsChecked)
        {
            selectedParts.Add("Bari");
        }

        if (BassCheckBox.IsChecked)
        {
            selectedParts.Add("Bass");
        }

        UserProfileSettings.SetSharingName(sharingName);
        UserProfileSettings.SetPreferredParts(selectedParts);

        await DisplayAlertAsync("Saved", "Sharing settings updated.", "OK");
    }
}
