using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace MuseSwitcher.Win;

public sealed class Account : INotifyPropertyChanged
{
    private string _email = "";
    private string _type = "cookie";
    private string _secret = "";
    private string _profileId = "";
    private long _lastUsed;
    private string _name = "";
    private string _password = "";
    private string _clientId = "";
    private string _refreshToken = "";

    [JsonPropertyName("email")]
    public string Email
    {
        get => _email;
        set => SetField(ref _email, value);
    }

    [JsonPropertyName("type")]
    public string Type
    {
        get => _type;
        set => SetField(ref _type, value);
    }

    [JsonPropertyName("secret")]
    public string Secret
    {
        get => _secret;
        set => SetField(ref _secret, value);
    }

    [JsonPropertyName("profileId")]
    public string ProfileId
    {
        get => _profileId;
        set => SetField(ref _profileId, value);
    }

    [JsonPropertyName("lastUsed")]
    public long LastUsed
    {
        get => _lastUsed;
        set => SetField(ref _lastUsed, value);
    }

    [JsonPropertyName("name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name
    {
        get => string.IsNullOrEmpty(_name) ? null : _name;
        set => SetField(ref _name, value ?? "");
    }

    [JsonPropertyName("password")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Password
    {
        get => string.IsNullOrEmpty(_password) ? null : _password;
        set => SetField(ref _password, value ?? "");
    }

    [JsonPropertyName("client_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ClientId
    {
        get => string.IsNullOrEmpty(_clientId) ? null : _clientId;
        set => SetField(ref _clientId, value ?? "");
    }

    [JsonPropertyName("refresh_token")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RefreshToken
    {
        get => string.IsNullOrEmpty(_refreshToken) ? null : _refreshToken;
        set => SetField(ref _refreshToken, value ?? "");
    }

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(_name) ? Email : _name;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? prop = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
        if (prop is nameof(Name) or nameof(Email))
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));
        }
    }
}

public sealed class AppConfig
{
    [JsonPropertyName("KeepAlive")]
    public int KeepAlive { get; set; } = 1;
}

public sealed class QuotaInfo
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("plan")]
    public string Plan { get; set; } = "";

    [JsonPropertyName("text")]
    public string Text { get; set; } = "";

    [JsonPropertyName("percent")]
    public int? Percent { get; set; }

    [JsonPropertyName("detail")]
    public string Detail { get; set; } = "";

    [JsonPropertyName("extra")]
    public string Extra { get; set; } = "";

    [JsonPropertyName("status")]
    public string Status { get; set; } = "";

    [JsonPropertyName("ts")]
    public long Ts { get; set; }

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; set; }
}

public sealed class CookieItem
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("value")]
    public string Value { get; set; } = "";

    [JsonPropertyName("domain")]
    public string Domain { get; set; } = "muse.ai";

    [JsonPropertyName("path")]
    public string Path { get; set; } = "/";

    [JsonPropertyName("expires")]
    public double Expires { get; set; } = -1;

    [JsonPropertyName("httpOnly")]
    public bool HttpOnly { get; set; }

    [JsonPropertyName("secure")]
    public bool Secure { get; set; }

    [JsonPropertyName("sameSite")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SameSite { get; set; }
}
