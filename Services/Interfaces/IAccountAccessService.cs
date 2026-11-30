using Packo.Models;

namespace Packo.Services.Interfaces;

public interface IAccountAccessService
{
    Task<AccountAccess> GetAsync(CancellationToken token);
}
