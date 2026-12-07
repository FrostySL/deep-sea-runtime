using System.Linq;
using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Invisible collision for one blocking volume; scripts switch it through its layers.</summary>
public partial class BlockingVolumeBody : StaticBody3D
{
    /// <summary>Stops the player but not game rays (shots, sight, use).</summary>
    public const uint PlayerLayer = 1u << 4;
    /// <summary>Stops game rays for volumes that also block zero-extent traces.</summary>
    public const uint RayLayer = 1u << 5;

    private BlockingVolumeFlags _flags = new();

    public static BlockingVolumeBody Create(LevelBlockingVolume volume)
    {
        var body = new BlockingVolumeBody { Name = volume.Name, CollisionMask = 0 };
        body.AddChild(new CollisionShape3D
        {
            Shape = new ConcavePolygonShape3D
            {
                Data = volume.Triangles.Select(v => new Godot.Vector3(v.X, v.Y, v.Z)).ToArray(),
                BackfaceCollision = true
            }
        });
        body.SetFlags(volume.Flags);
        return body;
    }

    public void Apply(ActorCollisionProperties change) => SetFlags(BlockingVolumeRules.Apply(_flags, change));

    private void SetFlags(BlockingVolumeFlags flags)
    {
        _flags = flags;
        CollisionLayer = (BlockingVolumeRules.BlocksPlayer(flags) ? PlayerLayer : 0u) |
            (BlockingVolumeRules.BlocksRays(flags) ? RayLayer : 0u);
    }
}
