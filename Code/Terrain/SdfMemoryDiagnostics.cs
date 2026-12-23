using Sandbox.Sdf;

namespace Grubs.Terrain;

/// <summary>
/// Console-command-driven diagnostics for SDF terrain memory usage.
/// Off by default – use <c>sdf_diag_dump</c> for a one-shot snapshot, or
/// <c>sdf_diag_interval &lt;seconds&gt;</c> to enable periodic logging.
/// </summary>
public static class SdfMemoryDiagnostics
{
    /// <summary>
    /// How often (in seconds) the periodic logger fires. 0 = disabled (default).
    /// </summary>
    [ConVar( "sdf_diag_interval" )]
    public static float Interval { get; set; } = 0f;

    /// <summary>
    /// When true, the periodic logger also prints a per-layer breakdown.
    /// </summary>
    [ConVar( "sdf_diag_verbose" )]
    public static bool Verbose { get; set; } = false;

    private static TimeSince _timeSinceLastLog;

    /// <summary>
    /// Call once per frame (e.g. from GrubsTerrain.OnUpdate) to drive periodic logging.
    /// Does nothing when <see cref="Interval"/> is zero.
    /// </summary>
    public static void Tick()
    {
        if ( Interval <= 0f ) return;
        if ( _timeSinceLastLog < Interval ) return;

        _timeSinceLastLog = 0f;
        Dump( Verbose );
    }

    /// <summary>
    /// Print a one-shot SDF memory snapshot to the console.
    /// Usage: <c>sdf_diag_dump</c>  or  <c>sdf_diag_dump 1</c> for verbose.
    /// </summary>
    [ConCmd( "sdf_diag_dump" )]
    public static void DumpCmd( int verbose = 0 )
    {
        Dump( verbose != 0 || Verbose );
    }

    private static void Dump( bool verbose )
    {
        var terrain = GrubsTerrain.Instance;
        if ( terrain is null || !terrain.IsValid() )
        {
            Log.Warning( "[SdfDiag] GrubsTerrain.Instance is null – no SDF world to inspect." );
            return;
        }

        var world = terrain.SdfWorld;
        if ( world is null || !world.IsValid() )
        {
            Log.Warning( "[SdfDiag] Sdf2DWorld is null or invalid." );
            return;
        }

        var allChunks = Game.ActiveScene.GetAllComponents<Sdf2DChunk>().ToList();
        var chunkCount = allChunks.Count;
        var modCount = world.ModificationCount;
        var pendingMesh = world.NeedsMeshUpdate;

        long cpuBufferBytes = 0;
        long gpuTexBytes = 0;
        var layerBuckets = new Dictionary<string, (int Chunks, long CpuBytes, long TexBytes)>();

        foreach ( var chunk in allChunks )
        {
            if ( chunk?.Resource is null ) continue;

            const int margin = 1;
            var quality = chunk.Resource.Quality;
            var arraySize = quality.ChunkResolution + margin * 2 + 1;
            var sampleCount = arraySize * arraySize;

            var chunkCpuBytes = (long)sampleCount * 2; // back + front buffer
            var texBytes = (long)arraySize * arraySize; // I8 single-channel

            cpuBufferBytes += chunkCpuBytes;
            gpuTexBytes += texBytes;

            if ( verbose )
            {
                var layerName = chunk.Resource.ResourceName ?? "(unknown)";
                if ( !layerBuckets.TryGetValue( layerName, out var bucket ) )
                    bucket = (0, 0, 0);

                layerBuckets[layerName] = (bucket.Chunks + 1, bucket.CpuBytes + chunkCpuBytes, bucket.TexBytes + texBytes);
            }
        }

        var cpuMB = cpuBufferBytes / (1024.0 * 1024.0);
        var gpuTexMB = gpuTexBytes / (1024.0 * 1024.0);

        Log.Info( "┌─────────────────────────────────────────────────────────────" );
        Log.Info( "│ [SdfDiag] SDF Terrain Memory Snapshot" );
        Log.Info( $"│  Chunks total          : {chunkCount}" );
        Log.Info( $"│  Modifications total   : {modCount}" );
        Log.Info( $"│  Mesh update pending   : {pendingMesh}" );
        Log.Info( $"│  CPU sample buffers    : {cpuMB:F2} MB  (2 × byte[] per chunk)" );
        Log.Info( $"│  GPU textures (I8 est) : {gpuTexMB:F2} MB  (1 byte/texel, ArraySize² per chunk)" );
        Log.Info( $"│  GPU meshes            : (not measurable via public API)" );

        if ( allChunks.Count > 0 && allChunks[0]?.Resource is not null )
        {
            const int margin = 1;
            var q = allChunks[0].Resource.Quality;
            var arraySize = q.ChunkResolution + margin * 2 + 1;
            var sampleCount = arraySize * arraySize;
            Log.Info( $"│  Per-chunk ArraySize   : {arraySize}  →  {sampleCount} samples" );
            Log.Info( $"│  Per-chunk CPU bytes   : {sampleCount * 2} B  ({sampleCount * 2 / 1024.0:F1} KB)" );
            Log.Info( $"│  Per-chunk tex bytes   : {arraySize * arraySize} B  ({arraySize * arraySize / 1024.0:F1} KB)" );
            Log.Info( $"│  Quality (res/size/max): {q.ChunkResolution} / {q.ChunkSize} / {q.MaxDistance}" );
        }

        if ( verbose && layerBuckets.Count > 0 )
        {
            Log.Info( "│" );
            Log.Info( "│  Per-layer breakdown:" );
            foreach ( var (layer, (lc, lcpu, ltex)) in layerBuckets )
                Log.Info( $"│    [{layer}]  chunks={lc}  cpu={lcpu / 1024.0:F1} KB  tex={ltex / 1024.0:F1} KB" );
        }

        Log.Info( "└─────────────────────────────────────────────────────────────" );
    }
}
