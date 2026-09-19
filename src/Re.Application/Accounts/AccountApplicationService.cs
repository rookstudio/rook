using System.Security.Cryptography;
using System.Text;
using Re.Abi;

namespace Re.Application.Accounts;

/// <summary>GUI-neutral account use cases with provider-private credential ownership.</summary>
internal sealed class AccountApplicationService(
    IProductAccountRepository repository,
    ISecretVault vault,
    IMicrosoftAccountProvider microsoft)
{
    public async Task<OperationResult<ProductAccount>> CreateOfflineAsync(
        string operationId,
        string accountId,
        string username,
        CancellationToken ct = default)
    {
        ValidateAccountId(accountId);
        ValidateOfflineName(username);
        ct.ThrowIfCancellationRequested();
        var account = new ProductAccount(
            accountId,
            "offline",
            OfflineUuid(username),
            username,
            ExpiresAt: null,
            IsOffline: true);
        await repository.SaveAsync(new StoredProductAccount(account, null), ct).ConfigureAwait(false);
        return OperationResult<ProductAccount>.Success(operationId, account);
    }

    public async Task<OperationResult<AccountLoginResult>> LoginMicrosoftAsync(
        string operationId,
        MicrosoftAccountLoginRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateAccountId(request.AccountId);
        var challenge = await microsoft.BeginAsync(ct).ConfigureAwait(false);
        if (request.Mode == AccountLoginMode.MachineReadable)
        {
            return OperationResult<AccountLoginResult>.Success(
                operationId,
                new AccountLoginResult(AccountLoginState.ChallengeRequired, challenge, null));
        }

        var authentication = await microsoft.CompleteAsync(challenge, ct).ConfigureAwait(false);
        return await SaveAuthenticationAsync(
            operationId,
            request.AccountId,
            authentication,
            oldCredential: null,
            ct).ConfigureAwait(false);
    }

    public async Task<OperationResult<ProductAccount>> RefreshAsync(
        string operationId,
        string accountId,
        CancellationToken ct = default)
    {
        var current = await RequiredAsync(accountId, ct).ConfigureAwait(false);
        if (current.CredentialHandle is not { } oldCredential || current.Account.IsOffline)
            return Failure<ProductAccount>(operationId, "account.refresh-unavailable", "The account cannot be refreshed.");

        var authentication = await vault.UseAsync(
            oldCredential,
            value => microsoft.RefreshAsync(AccountCredentialCodec.Decode(value), ct),
            ct).ConfigureAwait(false);
        var saved = await SaveAuthenticationAsync(
            operationId,
            accountId,
            authentication,
            oldCredential,
            ct).ConfigureAwait(false);
        return OperationResult<ProductAccount>.Success(
            operationId,
            saved.Value!.Account!,
            saved.Diagnostics);
    }

    public async Task<OperationResult<IReadOnlyList<ProductAccount>>> ListAsync(
        string operationId,
        CancellationToken ct = default)
    {
        var accounts = await repository.ListAsync(ct).ConfigureAwait(false);
        return OperationResult<IReadOnlyList<ProductAccount>>.Success(
            operationId,
            accounts.Select(item => item.Account)
                .OrderBy(account => account.Id, StringComparer.Ordinal)
                .ToArray());
    }

    public async Task<OperationResult<ProductAccount>> ShowAsync(
        string operationId,
        string accountId,
        CancellationToken ct = default)
    {
        var account = await repository.GetAsync(accountId, ct).ConfigureAwait(false);
        return account is null
            ? Failure<ProductAccount>(operationId, "account.not-found", "The account does not exist.")
            : OperationResult<ProductAccount>.Success(operationId, account.Account);
    }

    public async Task<OperationResult<ProductAccount>> UseAsync(
        string operationId,
        string accountId,
        CancellationToken ct = default)
    {
        var account = await repository.GetAsync(accountId, ct).ConfigureAwait(false);
        if (account is null)
            return Failure<ProductAccount>(operationId, "account.not-found", "The account does not exist.");
        await repository.SelectAsync(accountId, ct).ConfigureAwait(false);
        return OperationResult<ProductAccount>.Success(operationId, account.Account);
    }

    public async Task<OperationResult<ProductAccount>> LogoutAsync(
        string operationId,
        string accountId,
        CancellationToken ct = default)
    {
        var account = await repository.GetAsync(accountId, ct).ConfigureAwait(false);
        if (account is null)
            return Failure<ProductAccount>(operationId, "account.not-found", "The account does not exist.");

        if (!await repository.DeleteAsync(accountId, ct).ConfigureAwait(false))
            return Failure<ProductAccount>(operationId, "account.not-found", "The account does not exist.");
        if (account.CredentialHandle is { } credential)
            await vault.DeleteAsync(credential, ct).ConfigureAwait(false);
        return OperationResult<ProductAccount>.Success(operationId, account.Account);
    }

    private async Task<OperationResult<AccountLoginResult>> SaveAuthenticationAsync(
        string operationId,
        string accountId,
        ProviderAuthentication authentication,
        SecretRef? oldCredential,
        CancellationToken ct)
    {
        ValidateAuthentication(authentication);
        SecretRef? replacement = null;
        try
        {
            replacement = await vault.StoreAsync(
                AccountCredentialCodec.Encode(authentication.Credential), ct).ConfigureAwait(false);
            var account = new ProductAccount(
                accountId,
                "microsoft",
                authentication.ProfileId,
                authentication.Username,
                authentication.Credential.ExpiresAt,
                IsOffline: false);
            await repository.SaveAsync(
                new StoredProductAccount(account, replacement.Value), ct).ConfigureAwait(false);

            if (oldCredential is { } previous && previous != replacement.Value)
                await vault.DeleteAsync(previous, CancellationToken.None).ConfigureAwait(false);

            return OperationResult<AccountLoginResult>.Success(
                operationId,
                new AccountLoginResult(AccountLoginState.Completed, null, account));
        }
        catch
        {
            if (replacement is { } orphan)
            {
                try
                {
                    await vault.DeleteAsync(orphan, CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                }
            }
            throw;
        }
    }

    private async Task<StoredProductAccount> RequiredAsync(
        string accountId,
        CancellationToken ct)
    {
        ValidateAccountId(accountId);
        return await repository.GetAsync(accountId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The account does not exist.");
    }

    private static OperationResult<T> Failure<T>(
        string operationId,
        string code,
        string message) => OperationResult<T>.Failure(
            operationId,
            [new OperationDiagnostic(OperationDiagnosticSeverity.Error, code, message)]);

    private static void ValidateAuthentication(ProviderAuthentication authentication)
    {
        ArgumentNullException.ThrowIfNull(authentication);
        ArgumentException.ThrowIfNullOrWhiteSpace(authentication.ProfileId);
        ArgumentException.ThrowIfNullOrWhiteSpace(authentication.Username);
        ArgumentNullException.ThrowIfNull(authentication.Credential);
        ArgumentException.ThrowIfNullOrWhiteSpace(authentication.Credential.AccessToken);
    }

    private static void ValidateAccountId(string accountId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        if (accountId.Length > 64 || accountId.Any(character =>
                !char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_'))
            throw new ArgumentException("Account id must contain only ASCII letters, digits, '-' or '_'.", nameof(accountId));
    }

    private static void ValidateOfflineName(string username)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        if (username.Length is < 3 or > 16 || username.Any(character =>
                !char.IsAsciiLetterOrDigit(character) && character != '_'))
            throw new ArgumentException("Offline username must be 3-16 ASCII letters, digits or underscores.", nameof(username));
    }

    private static string OfflineUuid(string username)
    {
        var hash = MD5.HashData(Encoding.UTF8.GetBytes("OfflinePlayer:" + username));
        hash[6] = (byte)((hash[6] & 0x0f) | 0x30);
        hash[8] = (byte)((hash[8] & 0x3f) | 0x80);
        var hex = Convert.ToHexStringLower(hash);
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..]}";
    }
}
