// SPDX-License-Identifier: GPL-2.0-only
using System.Windows;
using Microsoft.Win32;

namespace NekoDrop;

public partial class MacImportWindow : Window
{
    public MacImportWindow()
    {
        InitializeComponent();
        Native.Chrome(this);
        Loaded += (_, _) => FolderButton.Focus();
        Closed += (_, _) => PassphraseBox.Clear();
    }

    void Folder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = L.T("aid.pickMac") };
        if (Native.ShowDialog(this, dialog, dialog.Title) != true) return;
        FolderBox.Text = dialog.FolderName;
        PassphraseBox.Clear();
        PassphrasePanel.Visibility = Visibility.Collapsed;
        ErrorText.Visibility = Visibility.Collapsed;
        ImportButton.IsEnabled = true;
    }

    internal static string? PickContacts(Window owner)
    {
        var dialog = new OpenFileDialog { Title = L.T("aid.pickVcf"), Filter = L.T("aid.vcfFilter") };
        return Native.ShowDialog(owner, dialog, dialog.Title) == true ? dialog.FileName : null;
    }

    void Contacts_Click(object sender, RoutedEventArgs e)
    {
        if (PickContacts(this) is { } file) ContactsBox.Text = file;
    }

    void Import_Click(object sender, RoutedEventArgs e)
    {
        var passphrase = PassphraseBox.Password;
        var contacts = ContactsBox.Text.Trim();
        var result = MacImport.Import(FolderBox.Text, passphrase.Length == 0 ? null : passphrase,
            contacts.Length == 0 ? null : contacts);
        if (result.Error == MacImportError.None)
        {
            DialogResult = true;
            return;
        }
        if (result.Error is MacImportError.NeedsPassphrase or MacImportError.WrongPassphrase)
        {
            PassphrasePanel.Visibility = Visibility.Visible;
            PassphraseBox.Clear();
            PassphraseBox.Focus();
        }
        ErrorText.Text = result.Error switch
        {
            MacImportError.MissingFile => L.F("aid.missing", result.MissingFile ?? ""),
            MacImportError.NeedsPassphrase => L.T("aid.needsPassphrase"),
            MacImportError.WrongPassphrase => L.T("aid.wrongPassphrase"),
            MacImportError.UnsupportedKey => L.T("aid.unsupportedKey"),
            MacImportError.BadCertificate => L.T("aid.badCertificate"),
            MacImportError.KeyMismatch => L.T("aid.keyMismatch"),
            MacImportError.ExpiredCertificate => L.T("aid.expiredCertificate"),
            MacImportError.BadRecord => L.T("aid.badRecord"),
            MacImportError.ContactsUnreadable => L.T("aid.contactsUnreadable"),
            MacImportError.WriteFailed => L.T("aid.importWriteFailed"),
            MacImportError.Busy => L.T("aid.importBusy"),
            _ => L.T("aid.importReadFailed"),
        };
        ErrorText.Visibility = Visibility.Visible;
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => Close();
}
