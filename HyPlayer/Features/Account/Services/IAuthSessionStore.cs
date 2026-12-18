using System.Collections.Generic;

namespace HyPlayer.Features.Account.Services;

public interface IAuthSessionStore
{
    IReadOnlyDictionary<string, string> Load();
    void Save(IReadOnlyDictionary<string, string> sessionValues);
}
