namespace Grubs.Bots;

public enum BotDifficulty
{
	Easy = 0,
	Normal = 1,
	Hard = 2
}

public readonly record struct BotDifficultySettings(
	float AimAngleJitterDeg,
	float ChargeErrorPercent,
	float WindAwareness,
	float AimSpeedDegPerSec,
	float ThinkTimeMin,
	float ThinkTimeMax,
	float UtilityNoise,
	bool AllowBackflips,
	bool AllowRetreat,
	bool AllowUtilityTools
)
{
	public static BotDifficultySettings For( BotDifficulty difficulty ) => difficulty switch
	{
		BotDifficulty.Easy => new(
			AimAngleJitterDeg: 7.5f,
			ChargeErrorPercent: 12f,
			WindAwareness: 0.4f,
			AimSpeedDegPerSec: 45f,
			ThinkTimeMin: 0.9f,
			ThinkTimeMax: 1.4f,
			UtilityNoise: 18f,
			AllowBackflips: false,
			AllowRetreat: false,
			AllowUtilityTools: false
		),
		BotDifficulty.Hard => new(
			AimAngleJitterDeg: 0.7f,
			ChargeErrorPercent: 1.5f,
			WindAwareness: 1.0f,
			AimSpeedDegPerSec: 105f,
			ThinkTimeMin: 0.5f,
			ThinkTimeMax: 0.85f,
			UtilityNoise: 4f,
			AllowBackflips: true,
			AllowRetreat: true,
			AllowUtilityTools: true
		),
		_ => new(
			AimAngleJitterDeg: 2.5f,
			ChargeErrorPercent: 5f,
			WindAwareness: 0.8f,
			AimSpeedDegPerSec: 70f,
			ThinkTimeMin: 0.7f,
			ThinkTimeMax: 1.15f,
			UtilityNoise: 10f,
			AllowBackflips: true,
			AllowRetreat: true,
			AllowUtilityTools: true
		),
	};
}
