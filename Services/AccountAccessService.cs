using System.Text.Json;
using Packo.Models;
using Packo.Services.Interfaces;

namespace Packo.Services;

public sealed class AccountAccessService(IPlacesTransport transport) : IAccountAccessService
{
    public async Task<AccountAccess> GetAsync(CancellationToken token)
    {
        using var response = await transport.SendAsync(new { action = "access" }, token);
        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized) throw new PlacesApiException("sign_in_required");
        if (!response.IsSuccessStatusCode) throw new HttpRequestException("Account access unavailable.", null, response.StatusCode);
        var result = JsonSerializer.Deserialize<AccountAccess>(await response.Content.ReadAsStringAsync(token),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        if (result is null || result.Plan is not ("demo" or "premium") || result.Quotas is null)
            throw new JsonException("Invalid account access response.");
        return result;
    }
}
