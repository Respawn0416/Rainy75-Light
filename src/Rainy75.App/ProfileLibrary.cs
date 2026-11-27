using System.IO;
using System.Text.Json;

namespace Rainy75.App;

internal sealed record ManagedProfile(Guid Id, string Name, string? ApplicationPath, LocalKeyboardProfile Settings);

internal sealed record ProfileCatalog(Guid? Selected, bool AutoSwitch, ManagedProfile[] Profiles)
{
    public static ProfileCatalog Empty { get; } = new(null, false, []);

    public void Validate()
    {
        if (Profiles is null || Profiles.Any(profile => profile is null || profile.Id == Guid.Empty ||
            string.IsNullOrWhiteSpace(profile.Name) || profile.Settings is null) ||
            Profiles.Select(profile => profile.Id).Distinct().Count() != Profiles.Length)
        {
            throw new InvalidDataException("本地配置档列表无效。");
        }
        foreach (var profile in Profiles)
        {
            profile.Settings.GetSettings();
        }
    }
}

internal sealed class ProfileLibrary(string path, string? portablePath = null)
{
    private string _path = portablePath is not null && File.Exists(portablePath) ? portablePath : path;

    internal static ProfileLibrary ForCurrentUser() => new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Rainy75Rebuild", "profiles.json"),
        Path.Combine(AppContext.BaseDirectory, "data", "profiles.json"));

    public async Task<ProfileCatalog> LoadAsync()
    {
        try
        {
            return await ReadAsync(_path);
        }
        catch (UnauthorizedAccessException) when (portablePath is not null && _path != portablePath)
        {
            _path = portablePath;
            return await ReadAsync(_path);
        }
    }

    private static async Task<ProfileCatalog> ReadAsync(string source)
    {
        if (!File.Exists(source))
        {
            return ProfileCatalog.Empty;
        }
        await using var stream = File.OpenRead(source);
        var catalog = await JsonSerializer.DeserializeAsync<ProfileCatalog>(stream) ??
            throw new InvalidDataException("本地配置档列表为空。");
        catalog.Validate();
        return catalog;
    }

    public async Task SaveAsync(ProfileCatalog catalog)
    {
        catalog.Validate();
        try
        {
            await LocalJson.WriteAsync(_path, catalog);
        }
        catch (UnauthorizedAccessException) when (portablePath is not null && _path != portablePath)
        {
            await LocalJson.WriteAsync(portablePath, catalog);
            _path = portablePath;
        }
    }
}

internal static class LocalJson
{
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    public static async Task WriteAsync<T>(string path, T value)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $".rainy75-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = File.Create(temp))
            {
                await JsonSerializer.SerializeAsync(stream, value, WriteOptions);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
