using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GreedyBackup.Client.Localization;
using GreedyBackup.Contracts;
using GreedyBackup.Contracts.Dto;

namespace GreedyBackup.Client.ViewModels;

/// <summary>Dialog view model for one storage target (add / edit / test connection).</summary>
public sealed partial class StorageTargetViewModel : ObservableObject
{
    private readonly BackupServiceClient _client;

    public string JobId { get; }
    public StorageTargetDto Target { get; }
    public bool IsNew { get; }

    public IReadOnlyList<OptionItem<StorageKind>> KindOptions { get; }

    [ObservableProperty] private StorageKind _kind;
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _location = string.Empty;
    [ObservableProperty] private string _domain = string.Empty;
    [ObservableProperty] private string _username = string.Empty;
    [ObservableProperty] private bool _hasStoredPassword;
    [ObservableProperty] private bool _removePassword;
    [ObservableProperty] private bool _usePassiveMode = true;
    [ObservableProperty] private bool _allowSelfSigned;
    [ObservableProperty] private int _throttleKbps;
    [ObservableProperty] private int _timeoutSeconds = 60;
    [ObservableProperty] private int _retryCount = 5;
    [ObservableProperty] private bool _isTesting;
    [ObservableProperty] private string? _testMessage;
    [ObservableProperty] private bool? _testOk;
    [ObservableProperty] private string? _validationError;

    /// <summary>Password typed by the user; kept out of the DTO until the job is saved.</summary>
    public string Password { get; set; } = string.Empty;

    public event Action<bool>? RequestClose;

    public StorageTargetViewModel(
        BackupServiceClient client,
        string jobId,
        StorageTargetDto target,
        bool isNew,
        string? pendingPassword = null,
        bool removePassword = false)
    {
        _client = client;
        JobId = jobId;
        Target = target;
        IsNew = isNew;

        KindOptions = new List<OptionItem<StorageKind>>
        {
            new(StorageKind.LocalFolder, Loc.Instance["Kind_LocalFolder"]),
            new(StorageKind.Smb, Loc.Instance["Kind_Smb"]),
            new(StorageKind.WebDav, Loc.Instance["Kind_WebDav"]),
            new(StorageKind.Ftp, Loc.Instance["Kind_Ftp"]),
            new(StorageKind.Ftps, Loc.Instance["Kind_Ftps"]),
        };

        _kind = target.Kind;
        _name = target.Name;
        _location = target.Location;
        _domain = target.Domain ?? string.Empty;
        _username = target.Username ?? string.Empty;
        _hasStoredPassword = target.HasPassword;
        _removePassword = removePassword;
        _usePassiveMode = target.UsePassiveMode;
        _allowSelfSigned = target.AllowSelfSignedCertificate;
        _throttleKbps = target.ThrottleKbps;
        _timeoutSeconds = target.TimeoutSeconds;
        _retryCount = target.RetryCount;
        Password = pendingPassword ?? string.Empty;
    }

    public string Title => Loc.Instance[IsNew ? "Storage_TitleNew" : "Storage_TitleEdit"];

    public bool ShowCredentials => Kind is StorageKind.Smb or StorageKind.WebDav or StorageKind.Ftp or StorageKind.Ftps;
    public bool ShowDomain => Kind == StorageKind.Smb;
    public bool ShowPassive => Kind is StorageKind.Ftp or StorageKind.Ftps;
    public bool ShowSelfSigned => Kind is StorageKind.WebDav or StorageKind.Ftps;
    public bool ShowBrowse => Kind == StorageKind.LocalFolder;

    public string LocationHint => Loc.Instance[Kind switch
    {
        StorageKind.LocalFolder => "Storage_LocationHintLocal",
        StorageKind.Smb => "Storage_LocationHintSmb",
        StorageKind.WebDav => "Storage_LocationHintWebDav",
        _ => "Storage_LocationHintFtp",
    }];

    public string PasswordStatus => Loc.Instance[HasStoredPassword && !RemovePassword ? "Storage_PasswordStored" : "Storage_PasswordNotStored"];
    public bool TestMessageVisible => !string.IsNullOrEmpty(TestMessage);
    public bool ValidationVisible => !string.IsNullOrEmpty(ValidationError);
    public bool CanRemovePassword => HasStoredPassword;
    public bool CanTest => !IsTesting;

    partial void OnValidationErrorChanged(string? value) => OnPropertyChanged(nameof(ValidationVisible));
    partial void OnIsTestingChanged(bool value) => OnPropertyChanged(nameof(CanTest));

    partial void OnKindChanged(StorageKind value)
    {
        OnPropertyChanged(nameof(ShowCredentials));
        OnPropertyChanged(nameof(ShowDomain));
        OnPropertyChanged(nameof(ShowPassive));
        OnPropertyChanged(nameof(ShowSelfSigned));
        OnPropertyChanged(nameof(ShowBrowse));
        OnPropertyChanged(nameof(LocationHint));
    }

    partial void OnHasStoredPasswordChanged(bool value)
    {
        OnPropertyChanged(nameof(PasswordStatus));
        OnPropertyChanged(nameof(CanRemovePassword));
    }

    partial void OnRemovePasswordChanged(bool value) => OnPropertyChanged(nameof(PasswordStatus));
    partial void OnTestMessageChanged(string? value) => OnPropertyChanged(nameof(TestMessageVisible));

    public StorageTargetDto BuildDto() => new()
    {
        Id = Target.Id,
        Kind = Kind,
        Name = Name.Trim(),
        Location = Location.Trim(),
        Domain = string.IsNullOrWhiteSpace(Domain) ? null : Domain.Trim(),
        Username = string.IsNullOrWhiteSpace(Username) ? null : Username.Trim(),
        HasPassword = !string.IsNullOrEmpty(Password) || (HasStoredPassword && !RemovePassword),
        UsePassiveMode = UsePassiveMode,
        AllowSelfSignedCertificate = AllowSelfSigned,
        CertificateThumbprint = Target.CertificateThumbprint,
        ThrottleKbps = Math.Max(0, ThrottleKbps),
        TimeoutSeconds = Math.Max(5, TimeoutSeconds),
        RetryCount = Math.Max(1, RetryCount),
    };

    private string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            return Loc.Instance["Storage_ValidationName"];
        }
        if (string.IsNullOrWhiteSpace(Location))
        {
            return Loc.Instance["Storage_ValidationLocation"];
        }
        return null;
    }

    [RelayCommand]
    private void Browse()
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = Loc.Instance["Storage_LocationHintLocal"],
            UseDescriptionForTitle = true,
        };
        if (Directory.Exists(Location))
        {
            dialog.SelectedPath = Location;
        }
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            Location = dialog.SelectedPath;
        }
    }

    [RelayCommand]
    private async Task TestAsync()
    {
        ValidationError = Validate();
        if (ValidationError is not null)
        {
            return;
        }

        IsTesting = true;
        TestMessage = null;
        TestOk = null;
        try
        {
            var password = string.IsNullOrEmpty(Password) ? null : Password;
            var result = await _client.TestStorageAsync(BuildDto(), JobId, password);
            TestOk = result.Success;
            var prefix = Loc.Instance[result.Success ? "Storage_TestOk" : "Storage_TestFailed"];
            var latency = result.LatencyMs is { } ms ? $" ({ms} ms)" : string.Empty;
            TestMessage = $"{prefix}: {result.Message}{latency}";
        }
        catch (Exception ex)
        {
            TestOk = false;
            TestMessage = $"{Loc.Instance["Storage_TestFailed"]}: {ex.Message}";
        }
        finally
        {
            IsTesting = false;
        }
    }

    [RelayCommand]
    private void Ok()
    {
        ValidationError = Validate();
        if (ValidationError is not null)
        {
            return;
        }
        RequestClose?.Invoke(true);
    }

    [RelayCommand]
    private void Cancel() => RequestClose?.Invoke(false);
}
