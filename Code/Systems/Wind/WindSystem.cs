namespace Grubs.Systems.Wind;

[Title( "Grubs - Wind System" ), Category( "Grubs/Systems" )]
public sealed class WindSystem : Component
{
    public static WindSystem Instance { get; private set; }

    /// <summary>
    /// Current wind force. Negative = left, positive = right. Range: -MaxWindForce to MaxWindForce.
    /// </summary>
    [Sync( SyncFlags.FromHost )]
    public float WindForce { get; private set; }

    /// <summary>
    /// Whether wind is enabled for the current match (replicated from host config).
    /// </summary>
    [Sync( SyncFlags.FromHost )]
    public bool WindEnabled { get; private set; } = true;

    /// <summary>
    /// Maximum wind speed, in the same units as arc trace wind force.
    /// </summary>
    [Property] public float MaxWindForce { get; set; } = 3f;

    protected override void OnStart()
    {
        Instance = this;

        if ( Networking.IsHost )
            WindEnabled = GrubsConfig.WindEnabled;
    }

    protected override void OnUpdate()
    {
        if ( !Networking.IsHost )
            return;

        if ( WindEnabled != GrubsConfig.WindEnabled )
        {
            WindEnabled = GrubsConfig.WindEnabled;
            if ( !WindEnabled )
                WindForce = 0f;
        }
    }

    /// <summary>
    /// Picks a new random wind value. Should only be called on host.
    /// </summary>
    public void Randomize()
    {
        if ( !Networking.IsHost )
            return;

        WindEnabled = GrubsConfig.WindEnabled;
        if ( !WindEnabled )
        {
            WindForce = 0f;
            return;
        }

        WindForce = Game.Random.Float( -MaxWindForce, MaxWindForce );
    }
}
