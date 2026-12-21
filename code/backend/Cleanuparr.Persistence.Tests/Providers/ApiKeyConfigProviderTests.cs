using Cleanuparr.Shared.Helpers;
using Shouldly;
using Xunit;

namespace Cleanuparr.Persistence.Tests.Providers;

public sealed class ApiKeyConfigProviderTests : IDisposable
{
    private const string Key = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private readonly List<string> _tempFiles = [];

    public void Dispose()
    {
        foreach (string file in _tempFiles)
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Resolve_blank_returns_null(string? raw)
    {
        ApiKeyConfigProvider.Resolve(raw).ShouldBeNull();
    }

    [Fact]
    public void Resolve_hex_key_returns_key()
    {
        ApiKeyConfigProvider.Resolve(Key).ShouldBe(Key);
    }

    [Fact]
    public void Resolve_uppercase_hex_key_returns_lowercase()
    {
        ApiKeyConfigProvider.Resolve(Key.ToUpperInvariant()).ShouldBe(Key);
    }

    [Fact]
    public void Resolve_trims_surrounding_whitespace()
    {
        ApiKeyConfigProvider.Resolve($"  {Key}\t").ShouldBe(Key);
    }

    [Theory]
    [InlineData(63)]
    [InlineData(65)]
    public void Resolve_file_with_wrong_length_key_throws(int length)
    {
        string path = CreateTempFile(new string('a', length));

        InvalidOperationException exception = Should.Throw<InvalidOperationException>(() => ApiKeyConfigProvider.Resolve(path));

        exception.Message.ShouldContain("does not contain a valid key");
    }

    [Fact]
    public void Resolve_non_hex_key_of_correct_length_throws()
    {
        Should.Throw<InvalidOperationException>(() => ApiKeyConfigProvider.Resolve(new string('z', 64)));
    }

    [Fact]
    public void Resolve_relative_path_throws()
    {
        Should.Throw<InvalidOperationException>(() => ApiKeyConfigProvider.Resolve("secrets/api-key"));
    }

    [Fact]
    public void Resolve_absolute_path_reads_key_from_file()
    {
        string path = CreateTempFile($"{Key}{Environment.NewLine}");

        ApiKeyConfigProvider.Resolve(path).ShouldBe(Key);
    }

    [Fact]
    public void Resolve_file_with_invalid_contents_throws_without_leaking_them()
    {
        const string contents = "super-secret-but-invalid";
        string path = CreateTempFile(contents);

        InvalidOperationException exception = Should.Throw<InvalidOperationException>(() => ApiKeyConfigProvider.Resolve(path));

        exception.Message.ShouldNotContain(contents);
    }

    [Fact]
    public void Resolve_missing_file_throws_naming_the_path()
    {
        string path = Path.Combine(Path.GetTempPath(), $"cleanuparr-missing-{Guid.NewGuid():N}");

        InvalidOperationException exception = Should.Throw<InvalidOperationException>(() => ApiKeyConfigProvider.Resolve(path));

        exception.Message.ShouldContain(path);
    }

    private string CreateTempFile(string contents)
    {
        string path = Path.Combine(Path.GetTempPath(), $"cleanuparr-apikey-{Guid.NewGuid():N}");
        File.WriteAllText(path, contents);
        _tempFiles.Add(path);

        return path;
    }
}
