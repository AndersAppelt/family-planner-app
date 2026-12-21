using Family.Core;
using Microsoft.Identity.Client;

namespace Outlook.Client;

/// <summary>
/// Signs in to a personal Microsoft account with MSAL and hands out Microsoft Graph access tokens.
/// The browser is only needed for <see cref="SignInAsync"/>; after that, tokens come from the saved refresh token.
/// </summary>
public sealed class OutlookSignIn
{
    private static readonly string[] Scopes = ["Calendars.ReadWrite"];

    private readonly IPublicClientApplication _application;

    public OutlookSignIn(string clientId, OutlookDataFolder dataFolder)
    {
        _application = PublicClientApplicationBuilder.Create(clientId)
            .WithAuthority(AadAuthorityAudience.PersonalMicrosoftAccount)
            .WithRedirectUri("http://localhost")
            .Build();
        _application.UserTokenCache.SetBeforeAccess(arguments =>
        {
            if (dataFolder.ReadTokenCache() is byte[] cache)
            {
                arguments.TokenCache.DeserializeMsalV3(cache);
            }
        });
        _application.UserTokenCache.SetAfterAccess(arguments =>
        {
            if (arguments.HasStateChanged)
            {
                dataFolder.WriteTokenCache(arguments.TokenCache.SerializeMsalV3());
            }
        });
    }

    /// <summary>Opens the system browser for the user to sign in; returns the account's user name.</summary>
    public async Task<Result<string>> SignInAsync(CancellationToken cancellationToken)
    {
        try
        {
            AuthenticationResult result = await _application.AcquireTokenInteractive(Scopes)
                .WithPrompt(Prompt.SelectAccount)
                .ExecuteAsync(cancellationToken);
            return result.Account.Username;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new Error("outlook.sign_in_timeout", "The sign-in was not finished in time.");
        }
        catch (Exception exception) when (exception is MsalException or HttpRequestException or IOException or UnauthorizedAccessException)
        {
            return new Error("outlook.sign_in_failed", $"Signing in to Outlook failed: {exception.Message}");
        }
    }

    /// <summary>Gets an access token without a browser, refreshing it when needed.</summary>
    public async Task<Result<string>> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        Error signInRequired = new("outlook.sign_in_required", "Not signed in to Outlook, or the sign-in expired. Ask the user to sign in with outlook_sign_in, or run the runner's login command.");
        try
        {
            IAccount? account = (await _application.GetAccountsAsync()).FirstOrDefault();
            if (account is null)
            {
                return signInRequired;
            }

            AuthenticationResult result = await _application.AcquireTokenSilent(Scopes, account).ExecuteAsync(cancellationToken);
            return result.AccessToken;
        }
        catch (MsalUiRequiredException)
        {
            return signInRequired;
        }
        catch (MsalClientException exception) when (exception.ErrorCode == MsalError.JsonParseError)
        {
            return signInRequired; // the saved token cache can't be read; signing in again writes a new one
        }
        catch (Exception exception) when (exception is MsalException or HttpRequestException or IOException or UnauthorizedAccessException)
        {
            return new Error("outlook.token_failed", $"Could not get an Outlook token: {exception.Message}");
        }
    }
}
