using DeepSea.Core;
using Godot;

namespace DeepSea.Game;

/// <summary>
/// Clean CharacterBody3D driven by IMovementProfile (Classic BioShock 1 by default),
/// plus first-person WeaponViewModel, footstep cadence, and optional Noclip flight (N).
/// </summary>
public partial class PlayerController : CharacterBody3D
{
    public IMovementProfile Profile { get; set; } = ClassicMovementProfile.Instance;
    public Camera3D Camera { get; private set; } = null!;
    public WeaponViewModel ViewModel { get; private set; } = null!;
    public bool Noclip { get; set; }
    public bool IsCrouching => _crouching;
    public bool InputLocked { get; set; }
    public bool MovementDisabled { get; set; }
    public float Yaw => _yaw;
    public float Pitch => _pitch;
    public bool IsMoving { get; private set; }
    public bool IsInWater => _inWater;
    public bool IsSwimming => _wasSwimming;
    public float WaterSurfaceY => _waterSurfaceY;
    public float CurrentWetness => _currentWetness;
    public Rid? LastFloorRid { get; private set; }
    public ulong? LastFloorColliderId { get; private set; }
    internal Vector3 CollisionCenter => _collider.GlobalPosition;
    public event Action? FootstepTriggered;
    public event Action<Rid>? MoverBumped;

    private CollisionShape3D _collider = null!;
    private CapsuleShape3D _capsule = null!;
    private bool _crouching;
    private bool _inWater;
    private bool _wasSwimming;
    private float _waterSurfaceY;
    private float _waterTime;
    private float _currentWetness;
    private float _swimRoll;
    private float _swimEyeOffset;
    private bool _pendingWaveDip;
    private float _waterWaveDipCooldown;
    private float _yaw;
    private float _pitch;
    private float _stepAccum;
    private Vector3 _shakeOffset;
    private float _shakeRoll;
    private float _shakePitch;
    private float _shakeYaw;
    private float _stepEyeOffset;
    private bool _hasScriptedMove;
    private Vector3 _scriptedWorldHorizontalDir;
    private Vector3? _lastVehicleAnchor;
    private bool _scriptedJump;
    private bool _scriptedCrouch;
    private const float MouseSensitivity = 0.0022f;
    private const float StepEyeRiseMetersPerSecond = 3.2f;

    public override void _Ready()
    {
        _capsule = new CapsuleShape3D
        {
            Radius = Profile.CapsuleRadiusMeters,
            Height = Profile.StandingHeightMeters
        };
        _collider = new CollisionShape3D
        {
            Shape = _capsule,
            Position = new Vector3(0, Profile.StandingHeightMeters * 0.5f, 0)
        };
        AddChild(_collider);

        Camera = new Camera3D
        {
            Fov = 62f, // Authentic BioShock Hor+ PC vertical FOV (DefaultFOV=75° 4:3 ≈ 59.4° vertical; 62° ≈ 94° hor @ 16:9)
            Near = 0.06f,
            Far = 450f,
            Position = new Vector3(0, Profile.EyeHeightStandingMeters, 0),
            Current = true
        };
        AddChild(Camera);

        ViewModel = new WeaponViewModel { Name = "WeaponViewModel" };
        Camera.AddChild(ViewModel);

        CollisionMask = ScriptedPropSurfaces.PlayerCollisionMask;
        FloorMaxAngle = Mathf.DegToRad(48f);
        FloorSnapLength = 0.35f;
    }

    public void UpdateWaterImmersion(bool inWater, float waterSurfaceY, float delta)
    {
        bool validWater = inWater && float.IsFinite(waterSurfaceY);
        float dt = float.IsFinite(delta) && delta > 0f ? delta : 0f;

        if (validWater)
        {
            if (!_inWater)
                _pendingWaveDip = true;
            _waterSurfaceY = waterSurfaceY;
            _waterTime += dt;
            if (_waterWaveDipCooldown > 0f)
                _waterWaveDipCooldown = MathF.Max(0f, _waterWaveDipCooldown - dt);
        }
        else
        {
            _waterTime = 0f;
            _waterWaveDipCooldown = 0f;
        }

        _inWater = validWater;
    }

    public bool ConsumeWaterBreachDip()
    {
        if (!_pendingWaveDip) return false;
        _pendingWaveDip = false;
        return true;
    }

    public void Teleport(Vector3 position, float yawRadians, float pitchRadians = 0f)
    {
        ClearCameraEffects();
        _stepEyeOffset = 0f;
        _inWater = false;
        _wasSwimming = false;
        _waterTime = 0f;
        _swimRoll = 0f;
        _swimEyeOffset = 0f;
        _pendingWaveDip = false;
        _waterWaveDipCooldown = 0f;
        _currentWetness = 0f;
        _lastVehicleAnchor = null;
        GlobalPosition = position;
        Velocity = Vector3.Zero;
        LastFloorRid = null;
        LastFloorColliderId = null;
        _yaw = yawRadians;
        _pitch = Math.Clamp(pitchRadians, -1.48f, 1.48f);
        ApplyLook();
    }

    public void SetLookAngles(float yawRadians, float pitchRadians)
    {
        if (!float.IsFinite(yawRadians) || !float.IsFinite(pitchRadians)) return;
        _yaw = yawRadians;
        _pitch = Math.Clamp(pitchRadians, -1.48f, 1.48f);
        ApplyLook();
    }

    public void ApplyForcedMoveStep(Vector3 position, float yawRadians, float pitchRadians)
    {
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
            return;
        _lastVehicleAnchor = null;
        GlobalPosition = position;
        Velocity = Vector3.Zero;
        if (float.IsFinite(yawRadians)) _yaw = yawRadians;
        if (float.IsFinite(pitchRadians)) _pitch = Math.Clamp(pitchRadians, -1.48f, 1.48f);
        ApplyLook();
    }

    public void SetScriptedMoveInput(Vector3 worldHorizontalDir, bool jump, bool crouch)
    {
        var horiz = new Vector3(worldHorizontalDir.X, 0f, worldHorizontalDir.Z);
        float lenSq = horiz.LengthSquared();
        _scriptedWorldHorizontalDir = lenSq > 1e-6f ? horiz / MathF.Sqrt(lenSq) : Vector3.Zero;
        _scriptedJump = jump;
        _scriptedCrouch = crouch;
        _hasScriptedMove = lenSq > 1e-6f || jump || crouch;
    }

    public void ClearScriptedMoveInput()
    {
        _hasScriptedMove = false;
        _scriptedWorldHorizontalDir = Vector3.Zero;
        _scriptedJump = false;
        _scriptedCrouch = false;
    }

    public void ApplyMoverCarry(Vector3 delta)
    {
        if (!Noclip && !_cutscenePhysicsDisabled && delta.LengthSquared() > 1e-10f)
            GlobalPosition += delta;
    }

    public void ApplyVehicleSocketCarry(
        Vector3 socketWorldPos,
        bool snap,
        float? socketWorldYawRadians = null,
        float yawDeltaRadians = 0f,
        float maxLocalOffsetMeters = 1.05f)
    {
        if (Noclip || _cutscenePhysicsDisabled ||
            !float.IsFinite(socketWorldPos.X) || !float.IsFinite(socketWorldPos.Y) || !float.IsFinite(socketWorldPos.Z))
            return;

        // UE2 pawn sockets mark the pawn's capsule center; PlayerController's origin is at the feet.
        Vector3 anchorFeetPos = socketWorldPos - Vector3.Up * (Profile.StandingHeightMeters * 0.5f);

        if (snap)
        {
            GlobalPosition = anchorFeetPos;
            Velocity = Vector3.Zero;
            _lastVehicleAnchor = anchorFeetPos;
            if (socketWorldYawRadians is { } initialYaw && float.IsFinite(initialYaw))
            {
                _yaw = initialYaw;
                _pitch = 0f;
                ApplyLook();
            }
            return;
        }

        bool hasYawDelta = float.IsFinite(yawDeltaRadians) && MathF.Abs(yawDeltaRadians) > 1e-6f;
        if (_lastVehicleAnchor is { } lastAnchor)
        {
            Vector3 localOffset = GlobalPosition - lastAnchor;
            if (hasYawDelta && (localOffset.X != 0f || localOffset.Z != 0f))
            {
                (float sinYaw, float cosYaw) = MathF.SinCos(yawDeltaRadians);
                localOffset = new Vector3(
                    cosYaw * localOffset.X + sinYaw * localOffset.Z,
                    localOffset.Y,
                    -sinYaw * localOffset.X + cosYaw * localOffset.Z);
            }
            GlobalPosition = anchorFeetPos + localOffset;
        }
        else
        {
            GlobalPosition = anchorFeetPos;
        }
        _lastVehicleAnchor = anchorFeetPos;

        if (hasYawDelta)
        {
            _yaw += yawDeltaRadians;
            ApplyLook();
        }

        if (!MovementDisabled && float.IsFinite(maxLocalOffsetMeters) && maxLocalOffsetMeters > 0f)
        {
            Vector3 pos = GlobalPosition;
            float dx = pos.X - anchorFeetPos.X;
            float dz = pos.Z - anchorFeetPos.Z;
            float distSq = dx * dx + dz * dz;
            float maxSq = maxLocalOffsetMeters * maxLocalOffsetMeters;
            if (distSq > maxSq && distSq > 1e-10f)
            {
                float scale = maxLocalOffsetMeters / MathF.Sqrt(distSq);
                GlobalPosition = new Vector3(anchorFeetPos.X + dx * scale, pos.Y, anchorFeetPos.Z + dz * scale);
            }
        }
    }

    public void ResetVehicleAnchor()
    {
        _lastVehicleAnchor = null;
    }

    public void ApplyCameraFeedback(Vector3 shakeOffsetMeters, float shakeRollRadians, float extraPitchRadians = 0f, float extraYawRadians = 0f)
    {
        _shakeOffset = shakeOffsetMeters;
        _shakeRoll = shakeRollRadians;
        _shakePitch = extraPitchRadians;
        _shakeYaw = extraYawRadians;
        ApplyLook();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (InputLocked) return;

        if (@event is InputEventMouseMotion mm && Input.MouseMode == Input.MouseModeEnum.Captured)
        {
            _yaw -= mm.Relative.X * MouseSensitivity;
            _pitch = Mathf.Clamp(_pitch - mm.Relative.Y * MouseSensitivity, -1.48f, 1.48f);
            ApplyLook();
        }
    }

    private void ApplyLook()
    {
        Rotation = new Vector3(0f, _yaw, 0f);
        float eye = _crouching ? Profile.EyeHeightCrouchMeters : Profile.EyeHeightStandingMeters;
        if (_cameraUsesPawnCenter)
            eye = _collider.Position.Y;
        Camera.Transform = new Transform3D(Basis.FromEuler(new(_pitch + _shakePitch, _shakeYaw, _shakeRoll + _swimRoll)) * _cameraRotation,
            Vector3.Up * (eye + _stepEyeOffset + _swimEyeOffset) + _shakeOffset + _cameraTranslation);
    }

    public override void _PhysicsProcess(double delta)
    {
        float dt = (float)delta;
        if (InputLocked || _cutscenePhysicsDisabled)
        {
            SetStepEyeOffset(0f);
            _wasSwimming = false;
            _swimRoll = 0f;
            _swimEyeOffset = 0f;
            IsMoving = false;
            ViewModel.UpdateRig(dt, false);
            return;
        }

        // Scripted movement lock (e.g. rising Bathysphere ride): keep mouse look 100% free
        // and let ApplyMoverCarry move Jack cleanly with the vehicle, while blocking WASD/gravity.
        if (MovementDisabled && !Noclip)
        {
            SetStepEyeOffset(0f);
            _wasSwimming = false;
            _swimRoll = 0f;
            _swimEyeOffset = 0f;
            Velocity = Vector3.Zero;
            IsMoving = false;
            ViewModel.UpdateRig(dt, false);
            return;
        }

        Vector2 moveInput = Vector2.Zero;
        if (Input.IsKeyPressed(Key.W)) moveInput.Y -= 1f;
        if (Input.IsKeyPressed(Key.S)) moveInput.Y += 1f;
        if (Input.IsKeyPressed(Key.A)) moveInput.X -= 1f;
        if (Input.IsKeyPressed(Key.D)) moveInput.X += 1f;
        if (moveInput.LengthSquared() > 1f) moveInput = moveInput.Normalized();

        if (Noclip)
        {
            SetStepEyeOffset(0f);
            _collider.Disabled = true;
            float speed = Input.IsKeyPressed(Key.Shift) ? 24f : 8.5f;
            Vector3 forward = -Camera.GlobalBasis.Z;
            Vector3 right = Camera.GlobalBasis.X;
            Vector3 dir = forward * (-moveInput.Y) + right * moveInput.X;
            if (Input.IsKeyPressed(Key.Space)) dir += Vector3.Up;
            if (Input.IsKeyPressed(Key.Ctrl)) dir += Vector3.Down;
            if (dir.LengthSquared() > 1f) dir = dir.Normalized();
            GlobalPosition += dir * speed * dt;
            Velocity = Vector3.Zero;
            IsMoving = dir.LengthSquared() > 0.01f;
            ViewModel.UpdateRig(dt, IsMoving);
            return;
        }

        _collider.Disabled = false;
        bool wantCrouch = _hasScriptedMove ? _scriptedCrouch : (Input.IsKeyPressed(Key.Ctrl) || Input.IsKeyPressed(Key.C));
        UpdateCrouch(wantCrouch);

        float moveSpeed = _crouching ? Profile.CrouchSpeedMetersPerSec : Profile.WalkSpeedMetersPerSec;

        Vector3 wishDir = _hasScriptedMove
            ? _scriptedWorldHorizontalDir
            : (Basis * new Vector3(moveInput.X, 0f, moveInput.Y)).Normalized();
        bool wantJump = _hasScriptedMove ? _scriptedJump : Input.IsKeyPressed(Key.Space);
        Vector3 vel = Velocity;
        float eyeHeight = _crouching ? Profile.EyeHeightCrouchMeters : Profile.EyeHeightStandingMeters;
        float waterFeetY = _waterSurfaceY + 0.16f - eyeHeight;
        bool onWalkableFloor = IsOnFloor() && GlobalPosition.Y >= waterFeetY - 0.22f;
        bool swimming = _inWater && !onWalkableFloor;

        if (swimming)
        {
            float swimSpeed = moveSpeed * 0.72f;
            float waveBob = MathF.Sin(_waterTime * 2.1f) * 0.025f + MathF.Sin(_waterTime * 1.3f + 0.7f) * 0.010f;
            float desiredY = waterFeetY + waveBob;
            float dragLerp = Math.Clamp(dt * 5.5f, 0f, 1f);
            vel.X = Mathf.Lerp(vel.X, wishDir.X * swimSpeed, dragLerp);
            vel.Z = Mathf.Lerp(vel.Z, wishDir.Z * swimSpeed, dragLerp);
            if (wantJump && GlobalPosition.Y >= waterFeetY - 0.35f)
            {
                vel.Y = MathF.Max(vel.Y, 3.6f);
            }
            else
            {
                float depthError = desiredY - GlobalPosition.Y;
                vel.Y = Mathf.Lerp(vel.Y, Math.Clamp(depthError * 4.5f, -3.0f, 4.5f), Math.Clamp(dt * 6.0f, 0f, 1f));
            }
        }
        else if (IsOnFloor())
        {
            vel.X = wishDir.X * moveSpeed;
            vel.Z = wishDir.Z * moveSpeed;
            if (wantJump && !_crouching)
                vel.Y = Profile.JumpSpeedMetersPerSec;
        }
        else
        {
            vel.X = Mathf.Lerp(vel.X, wishDir.X * moveSpeed, Profile.AirControl * dt * 10f);
            vel.Z = Mathf.Lerp(vel.Z, wishDir.Z * moveSpeed, Profile.AirControl * dt * 10f);
            vel.Y -= Profile.GravityMetersPerSecSq * dt;
        }

        bool wasOnFloor = IsOnFloor();
        Vector3 prevPos = GlobalPosition;

        Velocity = vel;
        MoveAndSlide();

        float slideY = GlobalPosition.Y;
        if ((wasOnFloor || swimming) && !wantJump && wishDir.LengthSquared() > 1e-4f)
            TryStepUp(prevPos, wishDir, swimming ? moveSpeed * 0.72f : moveSpeed, dt);

        if (wantJump)
            SetStepEyeOffset(0f);
        else if (GlobalPosition.Y > slideY || _stepEyeOffset < 0f)
        {
            // Carry the eye height across the lift and the following contact correction.
            // The capsule still takes its full step at the normal collision cadence.
            float offset = Math.Clamp(_stepEyeOffset + prevPos.Y - GlobalPosition.Y,
                -Profile.MaxStepHeightMeters, 0f);
            SetStepEyeOffset(Mathf.MoveToward(offset, 0f, StepEyeRiseMetersPerSecond * dt));
        }

        LastFloorRid = null;
        LastFloorColliderId = null;
        int colCount = GetSlideCollisionCount();
        for (int i = 0; i < colCount; i++)
        {
            var col = GetSlideCollision(i);
            var rid = col.GetColliderRid();
            if (col.GetNormal().Y > 0.5f)
            {
                LastFloorRid = rid;
                LastFloorColliderId = col.GetColliderId();
            }
            MoverBumped?.Invoke(rid);
        }

        bool nowOnWalkableFloor = IsOnFloor() && GlobalPosition.Y >= waterFeetY - 0.22f;
        bool nowSwimming = _inWater && !nowOnWalkableFloor;
        if (nowSwimming)
        {
            float waveBob = MathF.Sin(_waterTime * 2.1f) * 0.025f + MathF.Sin(_waterTime * 1.3f + 0.7f) * 0.010f;
            _swimRoll = MathF.Sin(_waterTime * 1.45f) * Mathf.DegToRad(1.8f);
            _swimEyeOffset = waveBob;
            _currentWetness = Mathf.MoveToward(_currentWetness, 1f, dt * 3.0f);

            float eyeWorldY = GlobalPosition.Y + eyeHeight + _swimEyeOffset;
            if (eyeWorldY <= _waterSurfaceY + 0.145f && _waterWaveDipCooldown <= 0f)
            {
                _pendingWaveDip = true;
                _waterWaveDipCooldown = 2.6f;
            }
        }
        else
        {
            if (_wasSwimming)
            {
                float prevEyeWorld = prevPos.Y + eyeHeight + _swimEyeOffset;
                float currEyeBase = GlobalPosition.Y + eyeHeight;
                _swimEyeOffset = Math.Clamp(prevEyeWorld - currEyeBase, -0.45f, 0.25f);
            }
            _swimRoll = Mathf.MoveToward(_swimRoll, 0f, dt * 0.12f);
            _swimEyeOffset = Mathf.MoveToward(_swimEyeOffset, 0f, dt / 0.75f);
            _currentWetness = Mathf.MoveToward(_currentWetness, _inWater ? 0.65f : 0f, dt / 10.0f);
        }
        if (nowSwimming || _wasSwimming || _swimRoll != 0f || _swimEyeOffset != 0f)
            ApplyLook();
        _wasSwimming = nowSwimming;

        float horizSpeed = new Vector2(Velocity.X, Velocity.Z).Length();
        IsMoving = (IsOnFloor() && horizSpeed > 0.4f) || (nowSwimming && horizSpeed > 0.35f);
        if (IsMoving)
        {
            _stepAccum += dt;
            float cadence = nowSwimming ? 0.68f : (_crouching ? 0.62f : 0.44f);
            if (_stepAccum >= cadence)
            {
                _stepAccum = 0f;
                FootstepTriggered?.Invoke();
            }
        }
        else
        {
            _stepAccum = 0.25f;
        }

        ViewModel.UpdateRig(dt, IsMoving);
    }

    private void TryStepUp(Vector3 startPos, Vector3 wishDir, float moveSpeed, float dt)
    {
        float desiredDist = moveSpeed * dt;
        if (desiredDist < 1e-4f) return;

        Vector3 actualDelta = GlobalPosition - startPos;
        float actualHoriz = new Vector2(actualDelta.X, actualDelta.Z).Length();
        if (actualHoriz >= desiredDist * 0.85f) return;

        bool hitWall = false;
        int slideCount = GetSlideCollisionCount();
        for (int i = 0; i < slideCount; i++)
        {
            if (GetSlideCollision(i).GetNormal().Y < 0.65f)
            {
                hitWall = true;
                break;
            }
        }
        if (!hitWall) return;

        float maxStep = Profile.MaxStepHeightMeters;
        var startXform = GlobalTransform;
        startXform.Origin = startPos;

        // 1) Sweep upward up to MaxStepHeightMeters without clipping ceilings.
        var upCol = new KinematicCollision3D();
        bool hitCeil = TestMove(startXform, new Vector3(0f, maxStep, 0f), upCol);
        float maxUp = hitCeil ? upCol.GetTravel().Y : maxStep;
        if (maxUp < 0.05f) return;

        // 2) Probe forward across the step lip (at least 0.16m so narrow stair treads clear cleanly).
        var liftedXform = startXform;
        liftedXform.Origin = startPos + new Vector3(0f, maxUp, 0f);
        float probeDist = MathF.Max(desiredDist, 0.16f);
        Vector3 probeMotion = new Vector3(wishDir.X * probeDist, 0f, wishDir.Z * probeDist);
        var fwdCol = new KinematicCollision3D();
        bool hitAhead = TestMove(liftedXform, probeMotion, fwdCol);
        Vector3 fwdTravel = hitAhead ? fwdCol.GetTravel() : probeMotion;
        float fwdLen = new Vector2(fwdTravel.X, fwdTravel.Z).Length();
        if (fwdLen <= actualHoriz + 0.015f) return;

        // Clamp applied forward step to this tick's actual movement budget so stairs never boost speed.
        float applyDist = MathF.Min(fwdLen, desiredDist);
        Vector3 applyHoriz = new Vector3(wishDir.X * applyDist, 0f, wishDir.Z * applyDist);

        // 3) Sweep back down to verify a walkable surface within MaxStepHeightMeters.
        var downStart = liftedXform;
        downStart.Origin = startPos + new Vector3(fwdTravel.X, maxUp, fwdTravel.Z);
        var downCol = new KinematicCollision3D();
        if (!TestMove(downStart, new Vector3(0f, -(maxUp + 0.06f), 0f), downCol)) return;
        if (downCol.GetNormal().Y < MathF.Cos(FloorMaxAngle)) return;

        float stepY = maxUp + downCol.GetTravel().Y;
        if (stepY <= 0.01f || stepY > maxStep + 0.02f) return;

        GlobalPosition = startPos + new Vector3(applyHoriz.X, stepY + 0.005f, applyHoriz.Z);
        Velocity = new Vector3(wishDir.X * moveSpeed, 0f, wishDir.Z * moveSpeed);
        ApplyFloorSnap();
    }

    private void UpdateCrouch(bool wantCrouch)
    {
        if (wantCrouch == _crouching) return;
        _crouching = wantCrouch;
        float h = _crouching ? Profile.CrouchHeightMeters : Profile.StandingHeightMeters;
        _capsule.Height = h;
        _collider.Position = new Vector3(0, h * 0.5f, 0);
        float eye = _crouching ? Profile.EyeHeightCrouchMeters : Profile.EyeHeightStandingMeters;
        Camera.Position = new Vector3(0, eye + _stepEyeOffset, 0);
    }

    private void SetStepEyeOffset(float offset)
    {
        if (offset == _stepEyeOffset) return;
        Camera.Position += Vector3.Up * (offset - _stepEyeOffset);
        _stepEyeOffset = offset;
    }
}
