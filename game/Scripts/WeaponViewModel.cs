using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>
/// Displays the active weapon or plasmid and animates the transition between them.
/// Uses the cached hand rig and its weapon sockets when available.
/// </summary>
public partial class WeaponViewModel : Node3D
{
    private Node3D _rightPivot = null!;
    private Node3D _wrenchMesh = null!;
    private Node3D _pistolMesh = null!;
    private OmniLight3D _muzzleLight = null!;

    private Node3D _leftPivot = null!;
    private OmniLight3D _plasmidLight = null!;
    private MeshInstance3D _lightningBeam = null!;

    // Authentic BioShock first-person animated hands rig (NEWPlayerHands.glb — 131 clips, 47 bones!)
    private Node3D? _fpRigContainer;
    private AnimationPlayer? _fpAnimPlayer;
    private Node3D? _socketWrenchHolder;
    private Node3D? _socketPistolHolder;
    private GltfRigLoader? _rigLoader;
    private ActiveWeaponKind _activeWeapon = ActiveWeaponKind.Wrench;
    private HandControlProfile _handProfile = new();
    private ActiveHandMode _lastRenderedHand = ActiveHandMode.Weapon;
    private HandSwapPhase _lastPhase = HandSwapPhase.Ready;

    private float _bobPhase;
    private float _swingTimer;
    private float _recoilTimer;
    private float _reloadTimer;
    private float _castTimer;
    private float _boltBeamTimer;
    private float _oneShotAnimTimer;
    private bool _holdCutscenePose;
    private ActiveSequenceActor? _activeHandSequence;

    public event Action<ActiveSequenceActor>? HandSequenceCompleted;
    public bool HasAnimatedHands => _fpAnimPlayer is not null;

    public override void _Ready()
    {
        BuildRightHand();
        BuildLeftHand();
        SetWeapon(ActiveWeaponKind.Wrench);
    }

    public void BindHandProfile(HandControlProfile profile)
    {
        _handProfile = profile;
        _lastRenderedHand = profile.ActiveHand;
        _lastPhase = profile.Phase;
        SyncHandVisibility();
    }

    /// <summary>Loads Jack's authentic NEWPlayerHands.glb skeletal rig + Hand_DIFF/NORM textures from the animation cache.</summary>
    public void InitializeAnimatedHands(GltfRigLoader rigLoader, BsmLevelData? level, GodotMaterialFactory? matFactory)
    {
        _rigLoader = rigLoader;
        if (_fpRigContainer is not null)
            return; // Keep loaded hands rig across map switches!

        var idleWrench = rigLoader.Catalog.TryResolveWeaponClip(ActiveWeaponKind.Wrench, WeaponAnimIntent.Idle);
        if (idleWrench is null) return;

        var rig = rigLoader.InstantiateForClip(idleWrench, level, matFactory, normalizeMeters: true, applySdkFlip: false);
        if (rig?.Player is null) return;

        // Align SDK GLB (-X forward, +Y up, -Z right) cleanly to Godot Camera (-Z forward, +Y up, +X right)
        _fpRigContainer = new Node3D
        {
            Name = "PlayerHands",
            Position = new Vector3(0.03f, -0.10f, 0.06f),
            Basis = new Basis(new Vector3(0f, 0f, 1f), new Vector3(0f, 1f, 0f), new Vector3(-1f, 0f, 0f))
        };
        DisableShadowsRecursive(rig.Root);
        _fpRigContainer.AddChild(rig.Root);
        AddChild(_fpRigContainer);

        _fpAnimPlayer = rig.Player;

        // Attach Wrench & Pistol weapon holders directly to Jack's hand bones/sockets!
        _socketWrenchHolder = new Node3D { Name = "SocketWrench" };
        _socketPistolHolder = new Node3D { Name = "SocketPistol", Visible = false };
        if (rig.Skeleton is not null)
        {
            if (!GltfRigLoader.AttachToBone(rig.Skeleton, new[] { "SOCKET_Wrench", "Bip01 R Hand" }, _socketWrenchHolder))
                _fpRigContainer.AddChild(_socketWrenchHolder);
            if (!GltfRigLoader.AttachToBone(rig.Skeleton, new[] { "SOCKET_Pistol", "Bip01 R Hand" }, _socketPistolHolder))
                _fpRigContainer.AddChild(_socketPistolHolder);
        }

        // Hide placeholder procedural hands when authentic animated BioShock hands are active
        _rightPivot.Visible = false;
        _leftPivot.Visible = false;
        PlayIdleAnimation();
    }

    private void BuildRightHand()
    {
        _rightPivot = new Node3D { Name = "RightHand", Position = new Vector3(0.30f, -0.26f, -0.48f) };
        AddChild(_rightPivot);

        var ironMat = new StandardMaterial3D { AlbedoColor = new Color(0.28f, 0.25f, 0.22f), Metallic = 0.72f, Roughness = 0.38f };
        var brassMat = new StandardMaterial3D { AlbedoColor = new Color(0.72f, 0.56f, 0.26f), Metallic = 0.78f, Roughness = 0.30f };
        var gripMat = new StandardMaterial3D { AlbedoColor = new Color(0.35f, 0.14f, 0.10f), Metallic = 0.15f, Roughness = 0.65f };

        _wrenchMesh = new Node3D { Name = "Wrench" };
        _wrenchMesh.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.036f, 0.34f, 0.042f) }, MaterialOverride = gripMat, Position = new Vector3(0f, -0.02f, 0f) });
        _wrenchMesh.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.044f, 0.10f, 0.075f) }, MaterialOverride = ironMat, Position = new Vector3(0f, 0.16f, -0.015f) });
        _wrenchMesh.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.038f, 0.045f, 0.11f) }, MaterialOverride = ironMat, Position = new Vector3(0f, 0.22f, -0.04f) });
        _wrenchMesh.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.018f, BottomRadius = 0.018f, Height = 0.048f }, MaterialOverride = brassMat, Position = new Vector3(0f, 0.11f, -0.01f), RotationDegrees = new Vector3(0f, 0f, 90f) });
        _wrenchMesh.RotationDegrees = new Vector3(14f, -12f, 8f);
        _rightPivot.AddChild(_wrenchMesh);

        _pistolMesh = new Node3D { Name = "Pistol", Visible = false };
        _pistolMesh.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.038f, 0.052f, 0.26f) }, MaterialOverride = ironMat, Position = new Vector3(0f, 0.06f, -0.08f) });
        _pistolMesh.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.026f, BottomRadius = 0.026f, Height = 0.065f }, MaterialOverride = brassMat, Position = new Vector3(0f, 0.055f, 0.01f), RotationDegrees = new Vector3(90f, 0f, 0f) });
        _pistolMesh.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.036f, 0.12f, 0.052f) }, MaterialOverride = gripMat, Position = new Vector3(0f, -0.02f, 0.06f), RotationDegrees = new Vector3(18f, 0f, 0f) });
        _muzzleLight = new OmniLight3D { Position = new Vector3(0.18f, -0.14f, -0.58f), LightColor = new Color(1.0f, 0.78f, 0.35f), LightEnergy = 0f, OmniRange = 6.5f };
        AddChild(_muzzleLight);
        _rightPivot.AddChild(_pistolMesh);
    }

    private void BuildLeftHand()
    {
        _leftPivot = new Node3D { Name = "LeftHand", Position = new Vector3(-0.32f, -0.28f, -0.44f) };
        AddChild(_leftPivot);

        var gloveMat = new StandardMaterial3D { AlbedoColor = new Color(0.18f, 0.19f, 0.22f), Roughness = 0.72f };
        var arcMat = new StandardMaterial3D { AlbedoColor = new Color(0.45f, 0.88f, 1.0f), EmissionEnabled = true, Emission = new Color(0.35f, 0.82f, 1.0f), EmissionEnergyMultiplier = 2.4f };

        _leftPivot.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.085f, 0.06f, 0.16f) }, MaterialOverride = gloveMat, RotationDegrees = new Vector3(12f, 18f, -8f) });
        _leftPivot.AddChild(new MeshInstance3D { Mesh = new SphereMesh { Radius = 0.028f, Height = 0.056f }, MaterialOverride = arcMat, Position = new Vector3(0.02f, 0.045f, -0.07f) });

        _plasmidLight = new OmniLight3D { Position = new Vector3(-0.22f, -0.18f, -0.50f), LightColor = new Color(0.35f, 0.82f, 1.0f), LightEnergy = 0.35f, OmniRange = 3.2f };
        AddChild(_plasmidLight);

        _lightningBeam = new MeshInstance3D
        {
            Visible = false,
            Mesh = new CylinderMesh { TopRadius = 0.012f, BottomRadius = 0.022f, Height = 1.0f },
            MaterialOverride = new StandardMaterial3D
            {
                AlbedoColor = new Color(0.65f, 0.95f, 1.0f),
                EmissionEnabled = true,
                Emission = new Color(0.45f, 0.88f, 1.0f),
                EmissionEnergyMultiplier = 5.5f,
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
            }
        };
        AddChild(_lightningBeam);
    }

    public void SetWeapon(ActiveWeaponKind weapon)
    {
        _activeWeapon = weapon;
        _wrenchMesh.Visible = weapon == ActiveWeaponKind.Wrench;
        _pistolMesh.Visible = weapon == ActiveWeaponKind.Pistol;
        SyncHandVisibility();
        if (HasAnimatedHands && _handProfile.ActiveHand == ActiveHandMode.Weapon)
        {
            var draw = _rigLoader?.Catalog.TryResolveWeaponClip(weapon, WeaponAnimIntent.Draw);
            if (GltfRigLoader.PlayClip(_fpAnimPlayer, draw?.Name, loop: false, blendSeconds: 0.08f, forceRestart: true))
                _oneShotAnimTimer = draw?.DurationSeconds > 0.05f ? Math.Min(draw.DurationSeconds, 0.45f) : 0.32f;
        }
    }

    public void ApplyOriginalWeaponMeshes(ArrayMesh? wrenchMesh, ArrayMesh? pistolMesh)
    {
        if (wrenchMesh is not null && wrenchMesh.GetSurfaceCount() > 0)
        {
            PopulateWeaponNode(_wrenchMesh, wrenchMesh, isWrench: true, isSocket: false);
            if (_socketWrenchHolder is not null)
                PopulateWeaponNode(_socketWrenchHolder, wrenchMesh, isWrench: true, isSocket: true);
        }
        if (pistolMesh is not null && pistolMesh.GetSurfaceCount() > 0)
        {
            PopulateWeaponNode(_pistolMesh, pistolMesh, isWrench: false, isSocket: false);
            if (_socketPistolHolder is not null)
                PopulateWeaponNode(_socketPistolHolder, pistolMesh, isWrench: false, isSocket: true);
        }
        SyncHandVisibility();
    }

    private static void PopulateWeaponNode(Node3D holder, ArrayMesh mesh, bool isWrench, bool isSocket)
    {
        foreach (Node c in holder.GetChildren()) c.QueueFree();
        var aabb = mesh.GetAabb();
        float maxDim = MathF.Max(0.05f, MathF.Max(aabb.Size.X, MathF.Max(aabb.Size.Y, aabb.Size.Z)));
        float scale = isSocket
            ? (isWrench ? 42f / maxDim : 36f / maxDim) // Socket bone is inside 0.01-scaled cm skeleton!
            : (isWrench ? 0.38f / maxDim : 0.34f / maxDim);
        bool hasTex = mesh.SurfaceGetMaterial(0) is ShaderMaterial sm && sm.GetShaderParameter("has_albedo").AsBool();
        var mi = new MeshInstance3D
        {
            Mesh = mesh,
            Scale = new Vector3(scale, scale, scale),
            Position = isSocket
                ? (isWrench ? new Vector3(-2.5f, 0.5f, 3.5f) : new Vector3(-2f, 2f, 0f))
                : (isWrench ? new Vector3(0.06f, -0.05f, -0.04f) : -aabb.GetCenter() * scale + new Vector3(0f, 0.03f, -0.06f)),
            RotationDegrees = isSocket
                ? (isWrench ? new Vector3(10f, -12f, 84f) : new Vector3(0f, 90f, 0f))
                : (isWrench ? new Vector3(14f, -24f, 96f) : new Vector3(0f, 90f, 0f)),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        if (!hasTex)
        {
            mi.MaterialOverride = new StandardMaterial3D
            {
                AlbedoColor = isWrench ? new Color(0.42f, 0.20f, 0.16f) : new Color(0.28f, 0.28f, 0.30f),
                Metallic = 0.72f,
                Roughness = 0.36f
            };
        }
        holder.AddChild(mi);
    }

    public void TriggerWrenchSwing()
    {
        _swingTimer = 0.34f;
        var clip = _rigLoader?.Catalog.TryResolveWeaponClip(ActiveWeaponKind.Wrench, WeaponAnimIntent.Attack);
        if (GltfRigLoader.PlayClip(_fpAnimPlayer, clip?.Name, loop: false, blendSeconds: 0.05f, forceRestart: true))
            _oneShotAnimTimer = clip?.DurationSeconds > 0.05f ? Math.Min(clip.DurationSeconds, 0.55f) : 0.36f;
    }

    public void TriggerPistolFire()
    {
        _recoilTimer = 0.16f;
        var clip = _rigLoader?.Catalog.TryResolveWeaponClip(ActiveWeaponKind.Pistol, WeaponAnimIntent.Attack);
        if (GltfRigLoader.PlayClip(_fpAnimPlayer, clip?.Name, loop: false, blendSeconds: 0.04f, forceRestart: true))
            _oneShotAnimTimer = clip?.DurationSeconds > 0.05f ? Math.Min(clip.DurationSeconds, 0.40f) : 0.24f;
    }

    public void TriggerReload(float duration)
    {
        _reloadTimer = duration;
        var clip = _rigLoader?.Catalog.TryResolveWeaponClip(ActiveWeaponKind.Pistol, WeaponAnimIntent.Reload);
        if (GltfRigLoader.PlayClip(_fpAnimPlayer, clip?.Name, loop: false, blendSeconds: 0.08f, forceRestart: true))
            _oneShotAnimTimer = Math.Max(duration, 0.8f);
    }

    public void TriggerElectroBolt(Vector3 localHitPoint)
    {
        _castTimer = 0.35f;
        _boltBeamTimer = 0.16f;

        var clip = _rigLoader?.Catalog.TryResolvePlasmidClip("Electro Bolt", PlasmidAnimIntent.Cast);
        if (GltfRigLoader.PlayClip(_fpAnimPlayer, clip?.Name, loop: false, blendSeconds: 0.05f, forceRestart: true))
            _oneShotAnimTimer = clip?.DurationSeconds > 0.05f ? Math.Min(clip.DurationSeconds, 0.55f) : 0.38f;

        Vector3 start = new Vector3(-0.24f, -0.20f, -0.46f);
        Vector3 diff = localHitPoint - start;
        float len = Math.Clamp(diff.Length(), 0.4f, 28f);
        if (_lightningBeam.Mesh is CylinderMesh cyl) cyl.Height = len;

        Vector3 mid = start + diff.Normalized() * (len * 0.5f);
        _lightningBeam.Position = mid;
        Vector3 dir = diff.Normalized();
        var up = MathF.Abs(dir.Dot(Vector3.Up)) > 0.95f ? Vector3.Right : Vector3.Up;
        _lightningBeam.Basis = Basis.LookingAt(dir, up) * new Basis(Vector3.Right, Mathf.Pi * 0.5f);
        _lightningBeam.Visible = true;
    }

    public bool PlayCutsceneHandClip(
        string clipName,
        float animationRate = 1f,
        bool holdFinalPose = false,
        bool loop = false,
        ActiveSequenceActor? sequence = null)
    {
        var clip = _rigLoader?.Catalog.TryResolveNamedClip(clipName);
        float rate = float.IsFinite(animationRate) && animationRate > 0.05f ? animationRate : 1f;
        if (GltfRigLoader.PlayClip(_fpAnimPlayer, clip?.Name ?? clipName, loop: loop, blendSeconds: 0.1f, forceRestart: true, speedScale: rate))
        {
            _holdCutscenePose = holdFinalPose && !loop;
            _activeHandSequence = sequence;
            float baseDur = clip?.DurationSeconds > 0.1f ? clip.DurationSeconds : 2.5f;
            _oneShotAnimTimer = loop ? 0f : baseDur / rate;
            return true;
        }
        return false;
    }

    public void StopCutsceneHandClip()
    {
        _holdCutscenePose = false;
        _activeHandSequence = null;
        _oneShotAnimTimer = 0f;
        if (_fpAnimPlayer is not null) _fpAnimPlayer.SpeedScale = 1f;
        if (HasAnimatedHands) PlayIdleAnimation();
    }

    public void UpdateRig(float dt, bool isMoving)
    {
        _bobPhase += dt * (isMoving ? 9.5f : 1.8f);
        float bobAmp = isMoving ? 0.014f : 0.003f;
        float bobX = MathF.Cos(_bobPhase * 0.5f) * bobAmp;
        float bobY = MathF.Sin(_bobPhase) * bobAmp;

        // React to Classic BioShock 1 single-hand swap transitions (Holster -> Draw)
        if (_handProfile.Phase != _lastPhase || _handProfile.ActiveHand != _lastRenderedHand)
        {
            if (_handProfile.Phase == HandSwapPhase.Holster && HasAnimatedHands)
            {
                string? holsterClip = _handProfile.ActiveHand == ActiveHandMode.Weapon
                    ? _rigLoader?.Catalog.TryResolveWeaponClip(_activeWeapon, WeaponAnimIntent.Holster)?.Name
                    : _rigLoader?.Catalog.TryResolvePlasmidClip("Electro Bolt", PlasmidAnimIntent.Holster)?.Name;
                if (GltfRigLoader.PlayClip(_fpAnimPlayer, holsterClip, loop: false, blendSeconds: 0.05f, forceRestart: true))
                    _oneShotAnimTimer = HandControlProfile.SwapSeconds * 0.5f;
            }
            else if (_handProfile.Phase == HandSwapPhase.Draw && HasAnimatedHands)
            {
                string? drawClip = _handProfile.ActiveHand == ActiveHandMode.Weapon
                    ? _rigLoader?.Catalog.TryResolveWeaponClip(_activeWeapon, WeaponAnimIntent.Draw)?.Name
                    : _rigLoader?.Catalog.TryResolvePlasmidClip("Electro Bolt", PlasmidAnimIntent.Draw)?.Name;
                if (GltfRigLoader.PlayClip(_fpAnimPlayer, drawClip, loop: false, blendSeconds: 0.05f, forceRestart: true))
                    _oneShotAnimTimer = HandControlProfile.SwapSeconds * 0.55f;
            }
            _lastPhase = _handProfile.Phase;
            _lastRenderedHand = _handProfile.ActiveHand;
            SyncHandVisibility();
        }

        if (_oneShotAnimTimer > 0f)
        {
            _oneShotAnimTimer = MathF.Max(0f, _oneShotAnimTimer - dt);
            if (_oneShotAnimTimer <= 0f)
            {
                if (_activeHandSequence is { } completed)
                {
                    _activeHandSequence = null;
                    HandSequenceCompleted?.Invoke(completed);
                }
                if (HasAnimatedHands && !_holdCutscenePose)
                {
                    if (_fpAnimPlayer is not null) _fpAnimPlayer.SpeedScale = 1f;
                    PlayIdleAnimation();
                }
            }
        }

        // Compute Classic 1-Hand dip offset during Holster/Draw
        float swapDip = _handProfile.Phase switch
        {
            HandSwapPhase.Holster => _handProfile.HolsterProgress * 0.22f,
            HandSwapPhase.Draw => (1f - _handProfile.DrawProgress) * 0.22f,
            _ => 0f
        };

        if (_fpRigContainer is not null)
            _fpRigContainer.Position = new Vector3(0.03f + bobX * 0.5f, -0.10f + bobY * 0.5f - swapDip * 0.35f, 0.06f);

        var rightPos = new Vector3(0.30f + bobX, -0.26f + bobY - swapDip, -0.48f);
        var rightRot = Vector3.Zero;

        if (_swingTimer > 0f)
        {
            _swingTimer = MathF.Max(0f, _swingTimer - dt);
            float p = 1f - (_swingTimer / 0.34f);
            float swing = MathF.Sin(p * MathF.PI);
            rightPos += new Vector3(-swing * 0.24f, swing * 0.06f, -swing * 0.18f);
            rightRot = new Vector3(-swing * 58f, swing * 32f, swing * 48f);
        }

        if (_recoilTimer > 0f)
        {
            _recoilTimer = MathF.Max(0f, _recoilTimer - dt);
            float r = _recoilTimer / 0.16f;
            rightPos += new Vector3(0f, r * 0.03f, r * 0.09f);
            rightRot += new Vector3(r * 16f, 0f, 0f);
            _muzzleLight.LightEnergy = r > 0.55f ? 5.5f : 0f;
        }
        else
        {
            _muzzleLight.LightEnergy = 0f;
        }

        if (_reloadTimer > 0f)
        {
            _reloadTimer = MathF.Max(0f, _reloadTimer - dt);
            float dip = MathF.Sin(Math.Clamp(_reloadTimer, 0f, 1.4f) / 1.4f * MathF.PI);
            rightPos += new Vector3(0f, -dip * 0.22f, 0f);
            rightRot += new Vector3(-dip * 35f, 0f, dip * 25f);
        }

        _rightPivot.Position = rightPos;
        _rightPivot.RotationDegrees = rightRot;

        var leftPos = new Vector3(-0.32f - bobX * 0.8f, -0.28f + bobY * 0.8f - swapDip, -0.44f);
        bool plasmidActive = _handProfile.ActiveHand == ActiveHandMode.Plasmid;
        if (_castTimer > 0f)
        {
            _castTimer = MathF.Max(0f, _castTimer - dt);
            float c = MathF.Sin((1f - _castTimer / 0.35f) * MathF.PI);
            leftPos += new Vector3(c * 0.10f, c * 0.12f, -c * 0.18f);
            _plasmidLight.LightEnergy = 0.6f + c * 4.5f;
        }
        else
        {
            _plasmidLight.LightEnergy = plasmidActive ? 0.35f + 0.15f * MathF.Sin(_bobPhase * 2.5f) : 0f;
        }
        _leftPivot.Position = leftPos;

        if (_boltBeamTimer > 0f)
        {
            _boltBeamTimer = MathF.Max(0f, _boltBeamTimer - dt);
            if (_boltBeamTimer <= 0f) _lightningBeam.Visible = false;
        }
    }

    private void SyncHandVisibility()
    {
        bool weaponActive = _handProfile.ActiveHand == ActiveHandMode.Weapon;

        if (HasAnimatedHands)
        {
            _rightPivot.Visible = false;
            _leftPivot.Visible = false;
            if (_socketWrenchHolder is not null)
                _socketWrenchHolder.Visible = weaponActive && _activeWeapon == ActiveWeaponKind.Wrench;
            if (_socketPistolHolder is not null)
                _socketPistolHolder.Visible = weaponActive && _activeWeapon == ActiveWeaponKind.Pistol;
        }
        else
        {
            _rightPivot.Visible = weaponActive;
            _leftPivot.Visible = !weaponActive;
        }
    }

    private void PlayIdleAnimation()
    {
        if (!HasAnimatedHands) return;
        bool weaponActive = _handProfile.ActiveHand == ActiveHandMode.Weapon;
        string? clip = weaponActive
            ? _rigLoader?.Catalog.TryResolveWeaponClip(_activeWeapon, WeaponAnimIntent.Idle)?.Name
            : _rigLoader?.Catalog.TryResolvePlasmidClip("Electro Bolt", PlasmidAnimIntent.Idle)?.Name;
        GltfRigLoader.PlayClip(_fpAnimPlayer, clip, loop: true, blendSeconds: 0.12f);
    }

    private static void DisableShadowsRecursive(Node node)
    {
        if (node is GeometryInstance3D gi)
            gi.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
        foreach (Node c in node.GetChildren()) DisableShadowsRecursive(c);
    }
}
