using Windows.Security.Credentials;

namespace YandexBooksDesktop.Services;

public sealed class SecureTokenStore
{
    private const string ResourceName = "YandexBooksDesktop.YandexOAuth";
    private const string UserName = "OAuthToken";

    public string? LoadToken()
    {
        try
        {
            var vault = new PasswordVault();
            var credentials = vault.FindAllByResource(ResourceName);
            var credential = credentials.FirstOrDefault(c => c.UserName == UserName);
            if (credential is null)
            {
                return null;
            }

            credential.RetrievePassword();
            return credential.Password;
        }
        catch
        {
            return null;
        }
    }

    public void SaveToken(string token)
    {
        ClearToken();
        var vault = new PasswordVault();
        vault.Add(new PasswordCredential(ResourceName, UserName, token));
    }

    public void ClearToken()
    {
        try
        {
            var vault = new PasswordVault();
            foreach (var credential in vault.FindAllByResource(ResourceName))
            {
                vault.Remove(credential);
            }
        }
        catch
        {
            // PasswordVault throws when no matching credentials exist.
        }
    }
}
