using DeepSea.Packages;
using Godot;
using Axis = Godot.Vector3.Axis;
using JointFlag = Godot.PhysicsServer3D.G6DofJointAxisFlag;
using JointParam = Godot.PhysicsServer3D.G6DofJointAxisParam;

namespace DeepSea.Game;

/// <summary>Simulates the installed pawn's capsule bodies and binds their poses to its visible skeletal rig.</summary>
internal sealed partial class EnemyRagdoll : Node3D
{
    private sealed record JointDrive(RigidBody3D BodyA, RigidBody3D BodyB, Transform3D FrameA, Transform3D FrameB,
        Quaternion Target, IReadOnlyList<HavokRagdollMotor> Motors);

    private readonly List<Rid> _joints = [];
    private readonly List<JointDrive> _drives = [];
    private RagdollPoseBinding _pose = null!;
    private RigidBody3D[] _bodies = [];
    private int _baseBody;
    private float _easeOutSeconds;
    private float _age;

    public Vector3 SearchPosition => _bodies[_baseBody].GlobalPosition;

    public static EnemyRagdoll? TryStart(Node3D owner, Skeleton3D skeleton, HavokRagdollRig rig,
        Transform3D nativePlacement, Vector3 velocity, float motorEaseOutSeconds)
    {
        var binding = RagdollPoseBinding.TryCreate(skeleton, rig, nativePlacement);
        if (binding is null || rig.Bodies.Any(body => body.MassKg is null) || rig.Joints.Any(joint => joint.Limits is null))
            return null;

        var corpse = new EnemyRagdoll { Name = "DeathPhysics", TopLevel = true, _pose = binding,
            _easeOutSeconds = motorEaseOutSeconds };
        corpse._baseBody = Enumerable.Range(0, rig.Bodies.Count).First(i => rig.Bodies[i].ParentIndex < 0);
        owner.AddChild(corpse);
        corpse.Initialize(rig, velocity);
        return corpse;
    }

    private void Initialize(HavokRagdollRig rig, Vector3 velocity)
    {
        _bodies = new RigidBody3D[rig.Bodies.Count];
        for (int i = 0; i < _bodies.Length; i++)
        {
            var data = rig.Bodies[i];
            var body = new RigidBody3D
            {
                Name = data.Name,
                Transform = _pose.InitialBodyPoses[i],
                Mass = data.MassKg!.Value,
                CollisionLayer = 0,
                CollisionMask = ScriptedPropSurfaces.WorldLayer,
                ContinuousCd = true,
                LinearVelocity = velocity,
                LinearDampMode = RigidBody3D.DampMode.Replace,
                LinearDamp = data.LinearDamping,
                AngularDampMode = RigidBody3D.DampMode.Replace,
                AngularDamp = data.AngularDamping,
                PhysicsMaterialOverride = new PhysicsMaterial { Friction = data.Friction, Bounce = data.Restitution },
                InputRayPickable = false
            };
            Vector3 from = Vector(data.CapsuleStartMeters);
            Vector3 to = Vector(data.CapsuleEndMeters);
            Vector3 shaft = to - from;
            var basis = shaft.IsZeroApprox() ? Basis.Identity : new Basis(new Quaternion(Vector3.Up, shaft.Normalized()));
            body.AddChild(new CollisionShape3D
            {
                Transform = new Transform3D(basis, (from + to) * 0.5f),
                Shape = new CapsuleShape3D { Radius = data.RadiusMeters, Height = shaft.Length() + 2f * data.RadiusMeters }
            });
            AddChild(body);
            _bodies[i] = body;
        }

        foreach (var joint in rig.Joints)
            AddJoint(joint);
    }

    private void AddJoint(HavokRagdollJoint data)
    {
        var a = _bodies[data.BodyA];
        var b = _bodies[data.BodyB];
        var frameA = Frame(data.FrameA);
        var frameB = Frame(data.FrameB);
        var joint = PhysicsServer3D.JointCreate();
        PhysicsServer3D.JointMakeGeneric6Dof(joint, a.GetRid(), frameA, b.GetRid(), frameB);
        PhysicsServer3D.JointDisableCollisionsBetweenBodies(joint, true);
        var limits = data.Limits!;
        // The Havok twist/plane axes are reflected into Godot's frame. Godot represents
        // the swing envelope with individual angular limits.
        ConstrainAxis(joint, Axis.X, -limits.TwistMaximumRadians, -limits.TwistMinimumRadians);
        ConstrainAxis(joint, Axis.Y, -limits.PlaneMaximumRadians, -limits.PlaneMinimumRadians);
        ConstrainAxis(joint, Axis.Z, -limits.ConeRadians, limits.ConeRadians);
        _joints.Add(joint);
        if (_easeOutSeconds > 0f && data.Motors.Count == 3)
        {
            var orientationA = a.GlobalBasis * frameA.Basis;
            var orientationB = b.GlobalBasis * frameB.Basis;
            var target = (orientationA.Inverse() * orientationB).GetRotationQuaternion();
            _drives.Add(new JointDrive(a, b, frameA, frameB, target, data.Motors));
        }
    }

    public void ApplyPose() => _pose.Apply(_bodies);

    public override void _PhysicsProcess(double delta)
    {
        float dt = (float)delta;
        _age += dt;
        if (_age >= _easeOutSeconds || _drives.Count == 0)
        {
            SetPhysicsProcess(false);
            return;
        }

        float remaining = 1f - _age / _easeOutSeconds;
        foreach (var drive in _drives)
        {
            var a = drive.BodyA;
            var b = drive.BodyB;
            var frame = a.GlobalBasis * drive.FrameA.Basis;
            var current = (frame.Inverse() * b.GlobalBasis * drive.FrameB.Basis).GetRotationQuaternion();
            var error = (drive.Target * current.Inverse()).Normalized();
            if (error.W < 0f) error = -error;
            float angle = error.GetAngle();
            var angles = angle > 0.0001f ? error.GetAxis() * angle : Vector3.Zero;
            var velocity = frame.Inverse() * (b.AngularVelocity - a.AngularVelocity);
            var inverseInertiaA = a.GetInverseInertiaTensor();
            var inverseInertiaB = b.GetInverseInertiaTensor();
            var localTorque = Vector3.Zero;
            for (int axis = 0; axis < 3; axis++)
            {
                var motor = drive.Motors[axis == 0 ? 0 : 3 - axis];
                Vector3 worldAxis = frame[axis];
                float inverseInertia = worldAxis.Dot(inverseInertiaA * worldAxis + inverseInertiaB * worldAxis);
                if (inverseInertia <= 0f) continue;
                float wantedVelocity = angles[axis] * motor.ProportionalRecoveryVelocity +
                    MathF.Sign(angles[axis]) * motor.ConstantRecoveryVelocity;
                float torque = (wantedVelocity * motor.Tau - velocity[axis] * motor.Damping) / (dt * inverseInertia);
                localTorque[axis] = Math.Clamp(torque, motor.MinimumForce * remaining, motor.MaximumForce * remaining);
            }
            var worldTorque = frame * localTorque;
            a.ApplyTorque(-worldTorque);
            b.ApplyTorque(worldTorque);
        }
    }

    public override void _ExitTree()
    {
        foreach (Rid joint in _joints)
            PhysicsServer3D.FreeRid(joint);
        _joints.Clear();
    }

    private static void ConstrainAxis(Rid joint, Axis axis, float lower, float upper)
    {
        PhysicsServer3D.Generic6DofJointSetFlag(joint, axis, JointFlag.EnableLinearLimit, true);
        PhysicsServer3D.Generic6DofJointSetParam(joint, axis, JointParam.LinearLowerLimit, 0f);
        PhysicsServer3D.Generic6DofJointSetParam(joint, axis, JointParam.LinearUpperLimit, 0f);
        PhysicsServer3D.Generic6DofJointSetFlag(joint, axis, JointFlag.EnableAngularLimit, true);
        PhysicsServer3D.Generic6DofJointSetParam(joint, axis, JointParam.AngularLowerLimit, lower);
        PhysicsServer3D.Generic6DofJointSetParam(joint, axis, JointParam.AngularUpperLimit, upper);
    }

    private static Transform3D Frame(HavokRagdollFrame data) => new(
        new Basis(new Quaternion(data.Rotation.X, data.Rotation.Y, data.Rotation.Z, data.Rotation.W)),
        Vector(data.PositionMeters));

    private static Vector3 Vector(System.Numerics.Vector3 value) => new(value.X, value.Y, value.Z);
}
