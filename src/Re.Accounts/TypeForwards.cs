using System.Runtime.CompilerServices;

// Account models and the provider seam moved to Re.Module.Contracts. Forwarding keeps a module
// built against the previous assembly layout loadable.
[assembly: TypeForwardedTo(typeof(global::Re.Accounts.AccountProviders))]
[assembly: TypeForwardedTo(typeof(global::Re.Accounts.Account))]
[assembly: TypeForwardedTo(typeof(global::Re.Accounts.AccountBinding))]
[assembly: TypeForwardedTo(typeof(global::Re.Accounts.AccountRefreshResult))]
[assembly: TypeForwardedTo(typeof(global::Re.Accounts.AccountCredential))]
[assembly: TypeForwardedTo(typeof(global::Re.Accounts.AccountCredentialCodec))]
[assembly: TypeForwardedTo(typeof(global::Re.Accounts.AccountCredentialProjection))]
[assembly: TypeForwardedTo(typeof(global::Re.Accounts.AccountChallengePresenter))]
[assembly: TypeForwardedTo(typeof(global::Re.Accounts.AccountLoginRequest))]
[assembly: TypeForwardedTo(typeof(global::Re.Accounts.AccountDraft))]
[assembly: TypeForwardedTo(typeof(global::Re.Accounts.AccountLoginResult))]
[assembly: TypeForwardedTo(typeof(global::Re.Accounts.AccountProviderException))]
[assembly: TypeForwardedTo(typeof(global::Re.Accounts.IAccountProvider))]
[assembly: TypeForwardedTo(typeof(global::Re.Accounts.OfflineIdentity))]
[assembly: TypeForwardedTo(typeof(global::Re.Accounts.IOfflineIdentities))]
