using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>
/// Displays the active weapon or plasmid and animates the transition between them.
/// Uses the native installed player-hands rig and its weapon sockets when available.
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

    private ScriptedHandMesh? _scriptedHandMesh;
    private NativeScriptedHands? _nativeHands;
    private NativeRigPlayer? _nativeGameplayHands;
    private Node3D? _nativeWrenchHolder;
    private Node3D? _nativePistolHolder;
    private EquippedElectroBoltIdle? _equippedIdle;
    private (FirstPersonVisualEffectBinding Binding, BsmLevelData Level, GodotMaterialFactory Materials)? _equippedDischarge;
    private PlayerState? _playerState;
    private ActiveWeaponKind _activeWeapon = ActiveWeaponKind.Wrench;
    private HandControlProfile _handProfile = new();
    private ActiveHandMode _lastRenderedHand = ActiveHandMode.Weapon;
    private HandSwapPhase _lastPhase = HandSwapPhase.Ready;

    // Procedural scripted-hand fallback for cutscenes when a clip is unavailable on the native rig.
    private Node3D _cutscenePivot = null!;
    private Node3D _cutsceneLeftArm = null!;
    private Node3D _cutsceneRightArm = null!;
    private Node3D _cutsceneAttachmentHolder = null!;
    private Node3D? _cutscenePlunger;
    private OmniLight3D _cutsceneGlowLight = null!;
    private bool _scriptedHandSequenceActive;
    private ScriptedHandAttachment? _activeAttachment;
    private string? _proceduralCutsceneClip;
    private float _proceduralCutsceneElapsed;
    private float _proceduralCutsceneDuration;
    private bool _proceduralCutsceneLoop;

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
    public event Action? EquippedElectroBoltReleased;
    internal bool IsEquippedElectroBoltCasting => _equippedIdle?.IsCasting == true;
    public bool HasAnimatedHands => _nativeGameplayHands is not null;
    public bool IsInScriptedHandCutscene =>
        _scriptedHandSequenceActive || _activeHandSequence is not null || _activeAttachment is not null || _proceduralCutsceneClip is not null;

    public override void _Ready()
    {
        BuildRightHand();
        BuildLeftHand();
        BuildProceduralCutsceneHands();
        SetWeapon(ActiveWeaponKind.Wrench);
    }

    public void BindPlayerState(PlayerState playerState)
    {
        _playerState = playerState;
        _activeWeapon = playerState.ActiveWeapon;
        SyncHandVisibility();
    }

    public void RefreshVisibility()
    {
        if (_playerState is not null)
            _activeWeapon = _playerState.ActiveWeapon;
        SyncHandVisibility();
        if (HasAnimatedHands && !IsInScriptedHandCutscene && _oneShotAnimTimer <= 0f)
            PlayIdleAnimation();
    }

    public void BindHandProfile(HandControlProfile profile)
    {
        _handProfile = profile;
        _lastRenderedHand = profile.ActiveHand;
        _lastPhase = profile.Phase;
        SyncHandVisibility();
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

    private void BuildProceduralCutsceneHands()
    {
        _cutscenePivot = new Node3D { Name = "ProceduralCutsceneHands", Visible = false };
        AddChild(_cutscenePivot);

        var sleeveMat = new StandardMaterial3D { AlbedoColor = new Color(0.55f, 0.53f, 0.48f), Roughness = 0.85f };
        var skinMat = new StandardMaterial3D { AlbedoColor = new Color(0.72f, 0.56f, 0.46f), Roughness = 0.78f };

        _cutsceneLeftArm = new Node3D { Name = "CutsceneLeftArm", Position = new Vector3(-0.24f, -0.24f, -0.44f) };
        _cutsceneLeftArm.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(0.085f, 0.075f, 0.34f) },
            MaterialOverride = sleeveMat,
            Position = new Vector3(0f, 0f, 0.14f),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
        _cutsceneLeftArm.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(0.072f, 0.056f, 0.14f) },
            MaterialOverride = skinMat,
            Position = new Vector3(0f, 0.005f, -0.07f),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
        _cutscenePivot.AddChild(_cutsceneLeftArm);

        _cutsceneRightArm = new Node3D { Name = "CutsceneRightArm", Position = new Vector3(0.24f, -0.24f, -0.44f) };
        _cutsceneRightArm.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(0.085f, 0.075f, 0.34f) },
            MaterialOverride = sleeveMat,
            Position = new Vector3(0f, 0f, 0.14f),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
        _cutsceneRightArm.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(0.072f, 0.056f, 0.14f) },
            MaterialOverride = skinMat,
            Position = new Vector3(0f, 0.005f, -0.07f),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
        _cutsceneAttachmentHolder = new Node3D { Name = "CutsceneAttachment", Position = new Vector3(-0.02f, 0.03f, -0.13f) };
        _cutsceneRightArm.AddChild(_cutsceneAttachmentHolder);
        _cutscenePivot.AddChild(_cutsceneRightArm);

        _cutsceneGlowLight = new OmniLight3D
        {
            Name = "CutsceneHandGlow",
            Position = new Vector3(0f, -0.10f, -0.38f),
            LightColor = new Color(0.95f, 0.25f, 0.22f),
            LightEnergy = 0f,
            OmniRange = 2.8f
        };
        _cutscenePivot.AddChild(_cutsceneGlowLight);
    }

    private void RebuildAttachmentVisuals(ScriptedHandAttachment? attachment)
    {
        _nativeHands?.SetAttachment(attachment, _scriptedHandMesh);
        _cutscenePlunger = null;
        RemovePropChildren(_cutsceneAttachmentHolder);

        if (attachment is null) return;

        if (_scriptedHandMesh?.Instantiate(attachment, procedural: true) is { } held)
            _cutsceneAttachmentHolder.AddChild(held);
        else
            BuildAttachmentProp(_cutsceneAttachmentHolder, attachment.AttachmentClassName, scale: 1f, capturePlunger: true);
    }

    internal void SetScriptedHandMesh(ScriptedHandMesh mesh)
    {
        _scriptedHandMesh = mesh;
        RebuildAttachmentVisuals(_activeAttachment);
    }

    internal void InitializeNativeHands(BsmLevelData level, GodotMaterialFactory materials,
        Action<AnimationEffectNotify>? notifySound = null)
    {
        ClearElectroBoltPresentation();
        _equippedDischarge = level.EquippedElectroBoltDischarge is { } binding ? (binding, level, materials) : null;
        if (_equippedIdle is not null)
        {
            RemoveChild(_equippedIdle.Root);
            _equippedIdle.Root.QueueFree();
            _equippedIdle = null;
        }
        if (_nativeHands is not null)
        {
            RemoveChild(_nativeHands.Root);
            _nativeHands.Root.QueueFree();
            _nativeHands = null;
        }
        if (_nativeGameplayHands is not null)
        {
            RemoveChild(_nativeGameplayHands.Root);
            _nativeGameplayHands.Root.QueueFree();
            _nativeGameplayHands = null;
            _nativeWrenchHolder = null;
            _nativePistolHolder = null;
        }
        if (level.NativePlayerHands is not { } source) return;
        _nativeHands = new NativeScriptedHands(source, level, materials, notifySound: notifySound);
        AddChild(_nativeHands.Root);
        _nativeHands.SetAttachment(_activeAttachment, _scriptedHandMesh);

        _nativeGameplayHands = NativeRigPlayer.TryCreate(source, level, materials, castShadows: false, name: "NativeGameplayHands");
        _nativeGameplayHands.Root.Basis = new Basis(Vector3.Forward, Vector3.Up, Vector3.Right);
        _nativeGameplayHands.Root.Visible = false;
        AddChild(_nativeGameplayHands.Root);

        _nativeWrenchHolder = new Node3D { Name = "NativeSocketWrench" };
        (_nativeGameplayHands.FindSocket("Wrench") ?? _nativeGameplayHands.FindSocket("R_Grip") ?? _nativeGameplayHands.Root)
            .AddChild(_nativeWrenchHolder);
        _nativePistolHolder = new Node3D { Name = "NativeSocketPistol", Visible = false };
        (_nativeGameplayHands.FindSocket("Pistol") ?? _nativeGameplayHands.FindSocket("R_Grip") ?? _nativeGameplayHands.Root)
            .AddChild(_nativePistolHolder);
        _rightPivot.Visible = false;
        _leftPivot.Visible = false;

        if (level.EquippedElectroBoltIdleClip is { } idleClip)
        {
            _equippedIdle = new EquippedElectroBoltIdle(idleClip, level.EquippedElectroBoltCast, source, level, materials);
            AddChild(_equippedIdle.Root);
        }
    }

    private static void RemovePropChildren(Node3D holder)
    {
        foreach (Node child in holder.GetChildren())
        {
            holder.RemoveChild(child);
            child.QueueFree();
        }
    }

    private void BuildAttachmentProp(Node3D holder, string attachmentClassName, float scale, bool capturePlunger)
    {
        var metalMat = new StandardMaterial3D { AlbedoColor = new Color(0.68f, 0.64f, 0.54f), Metallic = 0.72f, Roughness = 0.32f };
        var root = new Node3D { Name = "AttachmentProp", Scale = new Vector3(scale, scale, scale) };
        holder.AddChild(root);

        if (attachmentClassName.Contains("Hypo", StringComparison.OrdinalIgnoreCase))
        {
            var vialMat = new StandardMaterial3D
            {
                AlbedoColor = new Color(0.92f, 0.18f, 0.14f),
                EmissionEnabled = true,
                Emission = new Color(0.95f, 0.20f, 0.14f),
                EmissionEnergyMultiplier = 2.2f,
                Roughness = 0.24f
            };
            root.AddChild(new MeshInstance3D
            {
                Mesh = new CylinderMesh { TopRadius = 0.018f, BottomRadius = 0.018f, Height = 0.14f },
                MaterialOverride = vialMat,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });
            root.AddChild(new MeshInstance3D
            {
                Mesh = new CylinderMesh { TopRadius = 0.004f, BottomRadius = 0.002f, Height = 0.065f },
                MaterialOverride = metalMat,
                Position = new Vector3(0f, -0.095f, 0f),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });
            var plunger = new MeshInstance3D
            {
                Name = "Plunger",
                Mesh = new CylinderMesh { TopRadius = 0.010f, BottomRadius = 0.010f, Height = 0.08f },
                MaterialOverride = metalMat,
                Position = new Vector3(0f, 0.10f, 0f),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            root.AddChild(plunger);
            if (capturePlunger) _cutscenePlunger = plunger;
        }
        else if (attachmentClassName.Contains("Plasmid", StringComparison.OrdinalIgnoreCase))
        {
            var bottleMat = new StandardMaterial3D
            {
                AlbedoColor = new Color(0.28f, 0.80f, 1.0f),
                EmissionEnabled = true,
                Emission = new Color(0.28f, 0.80f, 1.0f),
                EmissionEnergyMultiplier = 2.4f,
                Roughness = 0.22f
            };
            root.AddChild(new MeshInstance3D
            {
                Mesh = new CylinderMesh { TopRadius = 0.026f, BottomRadius = 0.032f, Height = 0.13f },
                MaterialOverride = bottleMat,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });
            root.AddChild(new MeshInstance3D
            {
                Mesh = new CylinderMesh { TopRadius = 0.016f, BottomRadius = 0.018f, Height = 0.035f },
                MaterialOverride = metalMat,
                Position = new Vector3(0f, 0.075f, 0f),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });
        }
        else
        {
            // Photo / Wallet / generic scripted prop card
            var cardMat = new StandardMaterial3D
            {
                AlbedoColor = attachmentClassName.Contains("Wallet", StringComparison.OrdinalIgnoreCase)
                    ? new Color(0.28f, 0.19f, 0.13f)
                    : new Color(0.84f, 0.78f, 0.66f),
                Roughness = 0.75f
            };
            root.AddChild(new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new Vector3(0.11f, 0.08f, 0.008f) },
                MaterialOverride = cardMat,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });
        }
    }

    public void SetWeapon(ActiveWeaponKind weapon)
    {
        _activeWeapon = weapon;
        SyncHandVisibility();
        if (HasAnimatedHands && !IsInScriptedHandCutscene && _handProfile.ActiveHand == ActiveHandMode.Weapon &&
            (_playerState is null || _playerState.HasWeapon(weapon)))
        {
            if (PlayGameplayWeaponAnim(weapon, WeaponAnimIntent.Draw, loop: false, blendSeconds: 0.08f, forceRestart: true, out float dur))
                _oneShotAnimTimer = dur > 0.05f ? Math.Min(dur, 0.45f) : 0.32f;
        }
    }

    public void ApplyOriginalWeaponMeshes(ArrayMesh? wrenchMesh, ArrayMesh? pistolMesh)
    {
        if (wrenchMesh is not null && wrenchMesh.GetSurfaceCount() > 0)
        {
            PopulateWeaponNode(_wrenchMesh, wrenchMesh, isWrench: true);
            if (_nativeWrenchHolder is not null)
                PopulateNativeWeaponNode(_nativeWrenchHolder, wrenchMesh, isWrench: true);
        }
        if (pistolMesh is not null && pistolMesh.GetSurfaceCount() > 0)
        {
            PopulateWeaponNode(_pistolMesh, pistolMesh, isWrench: false);
            if (_nativePistolHolder is not null)
                PopulateNativeWeaponNode(_nativePistolHolder, pistolMesh, isWrench: false);
        }
        SyncHandVisibility();
    }

    private static void PopulateNativeWeaponNode(Node3D holder, ArrayMesh mesh, bool isWrench)
    {
        foreach (Node c in holder.GetChildren()) c.QueueFree();
        var aabb = mesh.GetAabb();
        float maxDim = MathF.Max(0.05f, MathF.Max(aabb.Size.X, MathF.Max(aabb.Size.Y, aabb.Size.Z)));
        float scale = isWrench ? 0.50f / maxDim : 0.30f / maxDim;
        bool hasTex = mesh.SurfaceGetMaterial(0) is ShaderMaterial sm && sm.GetShaderParameter("has_albedo").AsBool();
        var mi = new MeshInstance3D
        {
            Mesh = mesh,
            Scale = new Vector3(scale, scale, scale),
            Position = isWrench ? new Vector3(-0.058f, -0.072f, 0.014f) : new Vector3(0.045f, 0.025f, -0.008f),
            RotationDegrees = isWrench ? new Vector3(0f, 12f, 90f) : new Vector3(0f, 180f, 0f),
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

    private static void PopulateWeaponNode(Node3D holder, ArrayMesh mesh, bool isWrench)
    {
        foreach (Node c in holder.GetChildren()) c.QueueFree();
        var aabb = mesh.GetAabb();
        float maxDim = MathF.Max(0.05f, MathF.Max(aabb.Size.X, MathF.Max(aabb.Size.Y, aabb.Size.Z)));
        float scale = isWrench ? 0.38f / maxDim : 0.34f / maxDim;
        bool hasTex = mesh.SurfaceGetMaterial(0) is ShaderMaterial sm && sm.GetShaderParameter("has_albedo").AsBool();
        var mi = new MeshInstance3D
        {
            Mesh = mesh,
            Scale = new Vector3(scale, scale, scale),
            Position = isWrench ? new Vector3(0.06f, -0.05f, -0.04f) : -aabb.GetCenter() * scale + new Vector3(0f, 0.03f, -0.06f),
            RotationDegrees = isWrench ? new Vector3(14f, -24f, 96f) : new Vector3(0f, 90f, 0f),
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
        if (PlayGameplayWeaponAnim(ActiveWeaponKind.Wrench, WeaponAnimIntent.Attack, loop: false, blendSeconds: 0.05f, forceRestart: true, out float dur))
            _oneShotAnimTimer = dur > 0.05f ? Math.Min(dur, 0.55f) : 0.36f;
    }

    public void TriggerPistolFire()
    {
        _recoilTimer = 0.16f;
        if (PlayGameplayWeaponAnim(ActiveWeaponKind.Pistol, WeaponAnimIntent.Attack, loop: false, blendSeconds: 0.04f, forceRestart: true, out float dur))
            _oneShotAnimTimer = dur > 0.05f ? Math.Min(dur, 0.40f) : 0.24f;
    }

    public void TriggerReload(float duration)
    {
        _reloadTimer = duration;
        if (PlayGameplayWeaponAnim(ActiveWeaponKind.Pistol, WeaponAnimIntent.Reload, loop: false, blendSeconds: 0.08f, forceRestart: true, out _))
            _oneShotAnimTimer = Math.Max(duration, 0.8f);
    }

    internal bool TryBeginEquippedElectroBolt()
    {
        if (!CanUseEquippedElectroBolt() || _equippedIdle?.TryBeginCast() != true) return false;
        SyncHandVisibility();
        return true;
    }

    internal void CancelEquippedElectroBolt()
    {
        if (IsEquippedElectroBoltCasting) _equippedIdle?.SetActive(false);
    }

    internal void ClearElectroBoltPresentation()
    {
        CancelEquippedElectroBolt();
        EquippedElectroBoltEffect.ClearBelow(this);
        _castTimer = 0f;
        _boltBeamTimer = 0f;
        _lightningBeam.Hide();
    }

    public void TriggerElectroBolt(Vector3 localHitPoint)
    {
        _castTimer = 0.35f;
        if (PlayGameplayPlasmidAnim(_playerState?.ActivePlasmid ?? "Electro Bolt", PlasmidAnimIntent.Cast,
                loop: false, blendSeconds: 0.05f, forceRestart: true, out float dur))
            _oneShotAnimTimer = dur > 0.05f ? Math.Min(dur, 0.55f) : 0.38f;

        if (_equippedDischarge is { } discharge)
        {
            if (_equippedIdle?.IsCasting == true && discharge.Binding.AttachmentBone is { } idleSocket &&
                _equippedIdle.FindSocket(idleSocket) is { } idleMount &&
                EquippedElectroBoltEffect.TryPlay(discharge.Binding, discharge.Level, discharge.Materials, idleMount))
                return;
            if (_nativeGameplayHands is { } nativeHands &&
                discharge.Binding.AttachmentBone is { } nativeSocket &&
                nativeHands.FindSocket(nativeSocket) is { } nativeMount &&
                EquippedElectroBoltEffect.TryPlay(discharge.Binding, discharge.Level, discharge.Materials, nativeMount))
                return;
        }
        if (_equippedIdle?.IsPlaying == true) SyncHandVisibility();

        _boltBeamTimer = 0.16f;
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

    public void SetScriptedHandSequenceActive(bool active)
    {
        _scriptedHandSequenceActive = active;
        if (!active)
        {
            _nativeHands?.Stop(resetEffects: true);
            _proceduralCutsceneClip = null;
            _holdCutscenePose = false;
            _activeHandSequence = null;
            _cutsceneGlowLight.LightEnergy = 0f;
        }
        SyncHandVisibility();
    }

    public void ApplyScriptedHandAttachment(ScriptedHandAttachment attachment)
    {
        _activeAttachment = attachment;
        RebuildAttachmentVisuals(attachment);
        SyncHandVisibility();
    }

    public void RemoveScriptedHandAttachment()
    {
        _activeAttachment = null;
        RebuildAttachmentVisuals(null);
        SyncHandVisibility();
    }

    public bool PlayCutsceneHandClip(
        string clipName,
        float animationRate = 1f,
        bool holdFinalPose = false,
        bool loop = false,
        ActiveSequenceActor? sequence = null)
    {
        float rate = CutsceneDirector.HandPlaybackRate(animationRate);
        float? sourceDuration = sequence?.SourceDurationSeconds;
        string effectiveClip = string.IsNullOrWhiteSpace(clipName) ? "ScriptedHand" : clipName;
        if (_nativeHands?.TryPlay(effectiveClip, rate, loop) == true)
        {
            _proceduralCutsceneClip = null;
            _holdCutscenePose = holdFinalPose && !loop;
            _activeHandSequence = sequence;
            _oneShotAnimTimer = loop ? 0f : (sourceDuration ?? _nativeHands.DurationSeconds) / rate;
            SyncHandVisibility();
            return true;
        }
        _nativeHands?.Stop();

        // Procedural cutscene hand fallback when the clip is unavailable on the native hands rig.
        _proceduralCutsceneClip = effectiveClip;
        _proceduralCutsceneElapsed = 0f;
        _proceduralCutsceneDuration = (sourceDuration ?? EstimateCutsceneClipDuration(effectiveClip)) / rate;
        _proceduralCutsceneLoop = loop;
        _holdCutscenePose = holdFinalPose && !loop;
        _activeHandSequence = sequence;
        _oneShotAnimTimer = loop ? 0f : _proceduralCutsceneDuration;
        SyncHandVisibility();
        return true;
    }

    private static float EstimateCutsceneClipDuration(string clipName)
    {
        if (clipName.Contains("Injection", StringComparison.OrdinalIgnoreCase)) return 3.2f;
        if (clipName.Contains("Flourish", StringComparison.OrdinalIgnoreCase)) return 4.5f;
        if (clipName.Contains("LookAtPhoto", StringComparison.OrdinalIgnoreCase)) return 5.0f;
        return 2.2f;
    }

    public void StopCutsceneHandClip()
    {
        _nativeHands?.Stop();
        _holdCutscenePose = false;
        _activeHandSequence = null;
        _proceduralCutsceneClip = null;
        _proceduralCutsceneElapsed = 0f;
        _oneShotAnimTimer = 0f;
        _cutsceneGlowLight.LightEnergy = 0f;
        SyncHandVisibility();
        if (HasAnimatedHands && !IsInScriptedHandCutscene) PlayIdleAnimation();
    }

    public void UpdateRig(float dt, bool isMoving)
    {
        _nativeHands?.Advance(dt);
        _nativeGameplayHands?.Advance(dt);
        if (IsEquippedElectroBoltCasting && !CanUseEquippedElectroBolt()) CancelEquippedElectroBolt();
        if (_equippedIdle?.Advance(dt) == true) EquippedElectroBoltReleased?.Invoke();
        _bobPhase += dt * (isMoving ? 9.5f : 1.8f);
        float bobAmp = isMoving ? 0.014f : 0.003f;
        float bobX = MathF.Cos(_bobPhase * 0.5f) * bobAmp;
        float bobY = MathF.Sin(_bobPhase) * bobAmp;

        // React to Classic BioShock 1 single-hand swap transitions (Holster -> Draw)
        if (_handProfile.Phase != _lastPhase || _handProfile.ActiveHand != _lastRenderedHand)
        {
            if (_handProfile.Phase == HandSwapPhase.Holster && HasAnimatedHands && !IsInScriptedHandCutscene)
            {
                bool played = _handProfile.ActiveHand == ActiveHandMode.Weapon
                    ? PlayGameplayWeaponAnim(_activeWeapon, WeaponAnimIntent.Holster, loop: false, blendSeconds: 0.05f, forceRestart: true, out _)
                    : PlayGameplayPlasmidAnim(_playerState?.ActivePlasmid ?? "Electro Bolt", PlasmidAnimIntent.Holster, loop: false, blendSeconds: 0.05f, forceRestart: true, out _);
                if (played)
                    _oneShotAnimTimer = HandControlProfile.SwapSeconds * 0.5f;
            }
            else if (_handProfile.Phase == HandSwapPhase.Draw && HasAnimatedHands && !IsInScriptedHandCutscene)
            {
                bool played = _handProfile.ActiveHand == ActiveHandMode.Weapon
                    ? PlayGameplayWeaponAnim(_activeWeapon, WeaponAnimIntent.Draw, loop: false, blendSeconds: 0.05f, forceRestart: true, out _)
                    : PlayGameplayPlasmidAnim(_playerState?.ActivePlasmid ?? "Electro Bolt", PlasmidAnimIntent.Draw, loop: false, blendSeconds: 0.05f, forceRestart: true, out _);
                if (played)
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
                    if (!_holdCutscenePose) _proceduralCutsceneClip = null;
                    HandSequenceCompleted?.Invoke(completed);
                }
                SyncHandVisibility();
                if (HasAnimatedHands && !IsInScriptedHandCutscene && !_holdCutscenePose)
                    PlayIdleAnimation();
            }
        }

        if (_cutscenePivot.Visible)
            UpdateProceduralCutsceneHands(dt);

        // Compute Classic 1-Hand dip offset during Holster/Draw
        float swapDip = _handProfile.Phase switch
        {
            HandSwapPhase.Holster => _handProfile.HolsterProgress * 0.22f,
            HandSwapPhase.Draw => (1f - _handProfile.DrawProgress) * 0.22f,
            _ => 0f
        };

        if (_nativeGameplayHands is not null)
            _nativeGameplayHands.Root.Position = new Vector3(0.02f + bobX * 0.5f, -0.03f + bobY * 0.5f - swapDip * 0.35f, 0.03f);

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
        bool plasmidOwned = _playerState is null || _playerState.HasAnyPlasmid;
        bool plasmidActive = !IsInScriptedHandCutscene && plasmidOwned && _handProfile.ActiveHand == ActiveHandMode.Plasmid;
        if (_castTimer > 0f)
        {
            _castTimer = MathF.Max(0f, _castTimer - dt);
            if (_castTimer == 0f)
                SyncHandVisibility();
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

    private void UpdateProceduralCutsceneHands(float dt)
    {
        _proceduralCutsceneElapsed += dt;
        float dur = MathF.Max(0.25f, _proceduralCutsceneDuration);
        float p = _proceduralCutsceneLoop
            ? (_proceduralCutsceneElapsed % dur) / dur
            : Math.Clamp(_proceduralCutsceneElapsed / dur, 0f, 1f);
        string clip = _proceduralCutsceneClip ?? "";

        if (clip.Contains("Injection", StringComparison.OrdinalIgnoreCase) ||
            (_activeAttachment?.AttachmentClassName.Contains("Hypo", StringComparison.OrdinalIgnoreCase) == true))
        {
            float raise = Math.Clamp(p / 0.30f, 0f, 1f);
            float inject = Math.Clamp((p - 0.30f) / 0.25f, 0f, 1f);
            float plunge = Math.Clamp((p - 0.50f) / 0.28f, 0f, 1f);
            float retract = Math.Clamp((p - 0.82f) / 0.18f, 0f, 1f);
            float active = raise * (1f - retract);

            _cutsceneLeftArm.Position = new Vector3(-0.22f + active * 0.14f, -0.26f + active * 0.12f, -0.44f + active * 0.04f);
            _cutsceneLeftArm.RotationDegrees = new Vector3(12f * active, -26f * active, 32f * active);

            float jab = inject * (1f - retract);
            _cutsceneRightArm.Position = new Vector3(0.24f - active * 0.12f - jab * 0.11f, -0.24f + active * 0.16f - jab * 0.03f, -0.44f + active * 0.02f);
            _cutsceneRightArm.RotationDegrees = new Vector3(-10f * active, 28f * active, -24f * jab);
            if (_cutscenePlunger is not null)
                _cutscenePlunger.Position = new Vector3(0f, 0.10f - plunge * 0.065f, 0f);

            _cutsceneGlowLight.LightColor = plunge > 0.35f
                ? new Color(0.32f, 0.86f, 1.0f)
                : new Color(0.95f, 0.22f, 0.16f);
            _cutsceneGlowLight.LightEnergy = active * (1.2f + plunge * 3.0f);
        }
        else if (clip.Contains("Flourish", StringComparison.OrdinalIgnoreCase) ||
                 clip.Contains("Electric", StringComparison.OrdinalIgnoreCase) ||
                 clip.Contains("Bolt", StringComparison.OrdinalIgnoreCase))
        {
            float shake = MathF.Sin(_proceduralCutsceneElapsed * 44f) * 0.012f;
            float rise = MathF.Sin(Math.Clamp(p, 0f, 1f) * MathF.PI);
            _cutsceneLeftArm.Position = new Vector3(-0.14f + shake, -0.18f + rise * 0.10f, -0.38f);
            _cutsceneLeftArm.RotationDegrees = new Vector3(22f, -14f, MathF.Cos(_proceduralCutsceneElapsed * 38f) * 8f);
            _cutsceneRightArm.Position = new Vector3(0.14f - shake, -0.18f + rise * 0.10f, -0.38f);
            _cutsceneRightArm.RotationDegrees = new Vector3(22f, 14f, -MathF.Cos(_proceduralCutsceneElapsed * 38f) * 8f);
            _cutsceneGlowLight.LightColor = new Color(0.32f, 0.88f, 1.0f);
            _cutsceneGlowLight.LightEnergy = 1.8f + 2.2f * MathF.Abs(MathF.Sin(_proceduralCutsceneElapsed * 26f));
        }
        else
        {
            float lift = MathF.Sin(Math.Clamp(p, 0f, 1f) * MathF.PI * 0.85f);
            _cutsceneLeftArm.Position = new Vector3(-0.24f, -0.30f, -0.44f);
            _cutsceneLeftArm.RotationDegrees = Vector3.Zero;
            _cutsceneRightArm.Position = new Vector3(0.18f - lift * 0.10f, -0.24f + lift * 0.14f, -0.42f + lift * 0.06f);
            _cutsceneRightArm.RotationDegrees = new Vector3(14f * lift, 18f * lift, 0f);
            _cutsceneGlowLight.LightEnergy = _activeAttachment?.AttachmentClassName.Contains("Plasmid", StringComparison.OrdinalIgnoreCase) == true ? 1.4f : 0f;
        }
    }

    private bool CanUseEquippedElectroBolt() => !IsInScriptedHandCutscene &&
        _playerState?.HasElectroBolt == true && _handProfile.ActiveHand == ActiveHandMode.Plasmid &&
        _handProfile.Phase == HandSwapPhase.Ready;

    private void SyncHandVisibility()
    {
        bool equippedIdle = _equippedIdle?.SetActive(CanUseEquippedElectroBolt() &&
            (IsEquippedElectroBoltCasting || (_castTimer <= 0f && _oneShotAnimTimer <= 0f))) == true;
        bool useNative = _nativeHands?.IsPlaying == true && IsInScriptedHandCutscene;
        if (_nativeHands is not null) _nativeHands.Root.Visible = useNative;
        if (IsInScriptedHandCutscene)
        {
            bool showScriptedPose = _activeHandSequence is not null || _proceduralCutsceneClip is not null ||
                _activeAttachment is not null || _holdCutscenePose;
            _rightPivot.Visible = false;
            _leftPivot.Visible = false;
            _cutscenePivot.Visible = showScriptedPose && !useNative;
            if (_nativeGameplayHands is not null) _nativeGameplayHands.Root.Visible = false;
            return;
        }

        _cutscenePivot.Visible = false;
        _cutsceneGlowLight.LightEnergy = 0f;

        bool hasCurrentWeapon = _playerState is null || _playerState.HasWeapon(_activeWeapon);
        bool hasAnyPlasmid = _playerState is null || _playerState.HasAnyPlasmid;
        bool weaponActive = _handProfile.ActiveHand == ActiveHandMode.Weapon && hasCurrentWeapon;
        bool plasmidActive = _handProfile.ActiveHand == ActiveHandMode.Plasmid && hasAnyPlasmid;

        _wrenchMesh.Visible = weaponActive && _activeWeapon == ActiveWeaponKind.Wrench;
        _pistolMesh.Visible = weaponActive && _activeWeapon == ActiveWeaponKind.Pistol;

        bool useNativeGameplay = _nativeGameplayHands is not null;
        if (_nativeGameplayHands is not null)
            _nativeGameplayHands.Root.Visible = weaponActive || (plasmidActive && !equippedIdle);
        if (useNativeGameplay)
        {
            _rightPivot.Visible = false;
            _leftPivot.Visible = false;
            if (_nativeWrenchHolder is not null)
                _nativeWrenchHolder.Visible = weaponActive && _activeWeapon == ActiveWeaponKind.Wrench;
            if (_nativePistolHolder is not null)
                _nativePistolHolder.Visible = weaponActive && _activeWeapon == ActiveWeaponKind.Pistol;
        }
        else
        {
            _rightPivot.Visible = weaponActive;
            _leftPivot.Visible = plasmidActive && !equippedIdle;
        }
    }

    private void PlayIdleAnimation()
    {
        if (!HasAnimatedHands || IsInScriptedHandCutscene) return;
        bool weaponActive = _handProfile.ActiveHand == ActiveHandMode.Weapon;
        if (weaponActive && _playerState is not null && !_playerState.HasWeapon(_activeWeapon)) return;
        if (!weaponActive && _playerState is not null && !_playerState.HasAnyPlasmid) return;
        if (weaponActive)
            PlayGameplayWeaponAnim(_activeWeapon, WeaponAnimIntent.Idle, loop: true, blendSeconds: 0.12f, forceRestart: false, out _);
        else
            PlayGameplayPlasmidAnim(_playerState?.ActivePlasmid ?? "Electro Bolt", PlasmidAnimIntent.Idle, loop: true, blendSeconds: 0.12f, forceRestart: false, out _);
    }

    private bool PlayGameplayWeaponAnim(
        ActiveWeaponKind weapon,
        WeaponAnimIntent intent,
        bool loop,
        float blendSeconds,
        bool forceRestart,
        out float durationSeconds)
    {
        durationSeconds = 0f;
        if (_nativeGameplayHands is { } native)
        {
            var clip = NativeAnimationResolver.ResolveWeaponClip(native.Rig.Clips, weapon, intent);
            if (clip is not null && native.Play(clip.Name, loop, blendSeconds, forceRestart, allowPartial: false))
            {
                durationSeconds = clip.DurationSeconds;
                return true;
            }
        }

        return false;
    }

    private bool PlayGameplayPlasmidAnim(
        string plasmidName,
        PlasmidAnimIntent intent,
        bool loop,
        float blendSeconds,
        bool forceRestart,
        out float durationSeconds)
    {
        durationSeconds = 0f;
        if (_nativeGameplayHands is { } native)
        {
            var clip = NativeAnimationResolver.ResolvePlasmidClip(native.Rig.Clips, plasmidName, intent);
            if (clip is not null && native.Play(clip.Name, loop, blendSeconds, forceRestart, allowPartial: false))
            {
                durationSeconds = clip.DurationSeconds;
                return true;
            }
        }

        return false;
    }
}
