using Re.Product.Api;

namespace Rook.Desktop.Core.Library;

/// <summary>Partition of one library read-model row.</summary>
public enum LibraryGameSection
{
    /// <summary>An installed overview game card or an installed module-only game offer.</summary>
    Installed,

    /// <summary>A platform-compatible signed registry game offer that is not installed.</summary>
    Available,
}

/// <summary>One deterministic library/search row. Installed rows are built from overview game
/// cards enriched with the matching installed module and signed registry offer; installed module
/// offers without an overview card are kept as installed offer-only rows. Available rows are
/// signed registry game offers that do not map to an installed module or card. An associated
/// offer is kept exactly as the typed API returned it, including its installed version and update
/// flag. Trigger suggestions are advisory discovery only and never authorize installation.</summary>
/// <param name="Key">Stable row key: <c>game:&lt;gameId&gt;</c> for card rows or
/// <c>offer:&lt;offerId&gt;</c> for offer rows.</param>
/// <param name="Section">Installed or available partition.</param>
/// <param name="GameId">Known ecosystem game id, or null when a registry offer has no installed
/// card or contribution to name one.</param>
/// <param name="ModuleId">Installed module id, or the offered module id when no installed module
/// is attached.</param>
/// <param name="OfferId">Associated registry offer id, when one exists.</param>
/// <param name="DisplayName">Display name with deterministic fallback to card, offer,
/// contribution, module id and row key.</param>
/// <param name="Summary">Summary text from the card or offer when present.</param>
/// <param name="UpdateAvailable">Whether the associated offer reports an available update.</param>
/// <param name="Suggested">Whether at least one offer trigger matched an active host trigger.</param>
/// <param name="MatchedTriggers">Offered triggers that exactly matched active host trigger ids,
/// in offer trigger order.</param>
/// <param name="Tags">Offer tags as returned by the signed registry.</param>
/// <param name="ContributionFacts">Deterministic card, contribution and offer facts used by
/// search; keys and values are ordinal and sorted.</param>
/// <param name="Game">The installed overview card, when this row represents one.</param>
/// <param name="Module">The installed module mapped to this row, when one matched.</param>
/// <param name="Offer">The signed registry offer associated with this row, when one matched.</param>
public sealed record LibraryGameRow(
    string Key,
    LibraryGameSection Section,
    string? GameId,
    string? ModuleId,
    string? OfferId,
    string DisplayName,
    string? Summary,
    bool UpdateAvailable,
    bool Suggested,
    IReadOnlyList<string> MatchedTriggers,
    IReadOnlyList<string> Tags,
    IReadOnlyDictionary<string, string> ContributionFacts,
    GameCard? Game,
    ModuleInfo? Module,
    ModuleOffer? Offer)
{
    /// <summary>Whether this row belongs to the installed partition.</summary>
    public bool IsInstalled => Section == LibraryGameSection.Installed;

    /// <summary>Whether this row belongs to the available/not-installed partition.</summary>
    public bool IsAvailable => Section == LibraryGameSection.Available;

    /// <summary>Whether this row carries an installed overview game card.</summary>
    public bool HasGameCard => Game is not null;

    /// <summary>Whether an installed module is associated with this row.</summary>
    public bool HasModule => Module is not null;

    /// <summary>Whether a registry offer is associated with this row.</summary>
    public bool HasOffer => Offer is not null;

    /// <summary>Whether this installed row carries only a registry offer because no overview card
    /// was present for the installed module.</summary>
    public bool IsInstalledOfferOnly => IsInstalled && Game is null;

    /// <summary>Installed version from the offer comparison, falling back to the installed module
    /// manifest version when no offer is attached.</summary>
    public string? InstalledVersion => Offer?.InstalledVersion ?? Module?.Version;

    /// <summary>Version offered by the signed registry, when an offer is associated.</summary>
    public string? OfferedVersion => Offer?.Version;

    /// <summary>Identifier a navigation surface can pass to the game workspace, when known.
    /// Available offers never invent an ecosystem game id.</summary>
    public string? NavigationGameId => Game?.GameId ?? GameId;

    /// <summary>Module identifier a mutation surface can address for this row.</summary>
    public string? InstallModuleId => Offer?.Id ?? Module?.Id ?? ModuleId;

    /// <summary>Whether at least one offered trigger matched an active host trigger.</summary>
    public bool HasMatchedTriggers => MatchedTriggers.Count > 0;
}

/// <summary>One request from a library surface to install an available signed registry game
/// offer. It is a shell composition seam only: the library view model performs no installation,
/// carries no consent grant, and a trigger suggestion never authorizes the request.</summary>
/// <param name="RowKey">Key of the available row that requested installation.</param>
/// <param name="ModuleId">Module id named by the offer.</param>
/// <param name="GameId">Known game id for the row, or null when none is established.</param>
/// <param name="Offer">The signed registry offer exactly as the typed API returned it.</param>
/// <param name="WasSuggested">Whether a trigger suggestion marked the row; advisory only.</param>
public sealed record LibraryInstallRequest(
    string RowKey,
    string ModuleId,
    string? GameId,
    ModuleOffer Offer,
    bool WasSuggested)
{
    /// <summary>Version offered by the signed registry.</summary>
    public string Version => Offer.Version;

    /// <summary>Display name supplied by the signed registry offer.</summary>
    public string DisplayName => Offer.DisplayName;
}

/// <summary>Host-owned read-only source of detected application-install trigger ids. Core never
/// probes platform paths or references platform detector types; the host may back this with a
/// cached detector and refresh through its own implementation. Trigger ids are discovery hints
/// only and never authorize installation or execution.</summary>
public interface IActiveTriggerSource
{
    /// <summary>Returns the currently active trigger ids as a read-only snapshot. The library
    /// matches them by exact ordinal token against offer triggers; unknown or inactive triggers
    /// are ignored.</summary>
    IReadOnlySet<string> GetActiveTriggers();
}
