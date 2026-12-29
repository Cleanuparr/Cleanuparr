using System.Net.Http.Json;
using Cleanuparr.StressTests.Mock;

namespace Cleanuparr.StressTests.Driver;

public sealed class MockAdminClient
{
    private readonly HttpClient _http;

    public MockAdminClient(HttpClient http)
    {
        _http = http;
    }

    public async Task<IReadOnlyList<CategoryChange>> GetCategoryChangesAsync()
    {
        List<CategoryChange>? changes = await _http.GetFromJsonAsync<List<CategoryChange>>("/stress/category-changes");
        return changes ?? [];
    }
}
