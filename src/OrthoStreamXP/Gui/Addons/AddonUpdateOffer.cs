using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Gui;

/// <summary>The update of an add-on's card, for the window to show and, once confirmed, to install.</summary>
internal sealed record AddonUpdateOffer(AddonCard Card, AddonPlace Place, AddonRelease Release, UpdateOffer Offer);
