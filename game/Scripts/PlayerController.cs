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
    public bool InputLocked { get; set; }
    public bool MovementDisabled { get; set; }
    public float Yaw => _yaw;
    public float Pitch => _pitch;
    public bool IsMoving { get; private set; }
    public Rid? LastFloorRid { get; private set; }
    public event Action? FootstepTriggered;
    public event Action<Rid>? MoverBumped;

    private CollisionShape3D _collider = null!;
    private CapsuleShape3D _capsule = null!;
    private bool _crouching;
    private float _yaw;
    private float _pitch;
    private float _stepAccum;
    private Vector3 _shakeOffset;
    private float _shakeRoll;
    private const float MouseSensitivity = 0.0022f;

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

        FloorMaxAngle = Mathf.DegToRad(48f);
        FloorSnapLength = 0.35f;
    }

    public void Teleport(Vector3 position, float yawRadians, float pitchRadians = 0f)
    {
        GlobalPosition = position;
        Velocity = Vector3.Zero;
        LastFloorRid = null;
        _yaw = yawRadians;
        _pitch = Math.Clamp(pitchRadians, -1.48f, 1.48f);
        ApplyLook();
    }

    public void ApplyMoverCarry(Vector3 delta)
    {
        if (!Noclip && delta.LengthSquared() > 1e-10f)
            GlobalPosition += delta;
    }

    public void ApplyCameraFeedback(Vector3 shakeOffsetMeters, float shakeRollRadians)
    {
        _shakeOffset = shakeOffsetMeters;
        _shakeRoll = shakeRollRadians;
        float eyeY = _crouching ? Profile.EyeHeightCrouchMeters : Profile.EyeHeightStandingMeters;
        Camera.Position = new Vector3(_shakeOffset.X, eyeY + _shakeOffset.Y, _shakeOffset.Z);
        Camera.Rotation = new Vector3(_pitch, 0f, _shakeRoll);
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
        Camera.Rotation = new Vector3(_pitch, 0f, _shakeRoll);
    }

    public override void _PhysicsProcess(double delta)
    {
        float dt = (float)delta;
        if (InputLocked)
        {
            IsMoving = false;
            ViewModel.UpdateRig(dt, false);
            return;
        }

        // Scripted movement lock (e.g. rising Bathysphere ride): keep mouse look 100% free
        // and let ApplyMoverCarry move Jack cleanly with the vehicle, while blocking WASD/gravity.
        if (MovementDisabled && !Noclip)
        {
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
        bool wantCrouch = Input.IsKeyPressed(Key.Ctrl) || Input.IsKeyPressed(Key.C);
        UpdateCrouch(wantCrouch);

        float moveSpeed = _crouching ? Profile.CrouchSpeedMetersPerSec : Profile.WalkSpeedMetersPerSec;

        Vector3 wishDir = (Basis * new Vector3(moveInput.X, 0f, moveInput.Y)).Normalized();
        Vector3 vel = Velocity;

        if (IsOnFloor())
        {
            vel.X = wishDir.X * moveSpeed;
            vel.Z = wishDir.Z * moveSpeed;
            if (Input.IsKeyPressed(Key.Space) && !_crouching)
                vel.Y = Profile.JumpSpeedMetersPerSec;
        }
        else
        {
            vel.X = Mathf.Lerp(vel.X, wishDir.X * moveSpeed, Profile.AirControl * dt * 10f);
            vel.Z = Mathf.Lerp(vel.Z, wishDir.Z * moveSpeed, Profile.AirControl * dt * 10f);
            vel.Y -= Profile.GravityMetersPerSecSq * dt;
        }

        Velocity = vel;
        MoveAndSlide();

        LastFloorRid = null;
        int colCount = GetSlideCollisionCount();
        for (int i = 0; i < colCount; i++)
        {
            var col = GetSlideCollision(i);
            var rid = col.GetColliderRid();
            if (col.GetNormal().Y > 0.5f)
                LastFloorRid = rid;
            MoverBumped?.Invoke(rid);
        }

        float horizSpeed = new Vector2(Velocity.X, Velocity.Z).Length();
        IsMoving = IsOnFloor() && horizSpeed > 0.4f;
        if (IsMoving)
        {
            _stepAccum += dt;
            if (_stepAccum >= (_crouching ? 0.62f : 0.44f))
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

    private void UpdateCrouch(bool wantCrouch)
    {
        if (wantCrouch == _crouching) return;
        _crouching = wantCrouch;
        float h = _crouching ? Profile.CrouchHeightMeters : Profile.StandingHeightMeters;
        _capsule.Height = h;
        _collider.Position = new Vector3(0, h * 0.5f, 0);
        Camera.Position = new Vector3(0, _crouching ? Profile.EyeHeightCrouchMeters : Profile.EyeHeightStandingMeters, 0);
    }
}
