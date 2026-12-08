using Packo.Models.Enums;

namespace Packo.Messages;

public sealed record TripCoverChangedMessage(int LocalTripId, string LocalUserId, CoverThemeType CoverTheme);
