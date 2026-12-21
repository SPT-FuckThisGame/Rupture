using System;
using System.Collections.Generic;
using UnityEngine;

namespace Rupture.Ragdolls.External;

/// <summary>
/// Muscle tone of the anatomical joints: a damped pull towards the neutral posture that stiffens towards each limit (end-feel).
/// Frequencies are natural frequencies in rad/s, so the same values feel the same on light and heavy limbs.
/// </summary>
public readonly struct JointTone
{
	/// <summary>
	/// Default <see cref="Frequency"/> (rad/s), measured in scripts/Test-RagdollRig.ps1 together with the other defaults. A
	/// constant pull of 3 rad/s and above holds corpses up on their knees until PhysX puts them to sleep there;
	/// <see cref="DefaultFadeSeconds"/> lets a stronger pull calm the fall and still let propped bodies slump.
	/// </summary>
	public const float DefaultFrequency = 4f;
	/// <summary>Default <see cref="EndFeelFrequency"/> (rad/s).</summary>
	public const float DefaultEndFeelFrequency = 32f;
	/// <summary>
	/// Default <see cref="EndFeelOnset"/>. Earlier onsets (0.5) keep deeply flexed knees stiff enough to hold kneeling corpses
	/// up; later ones (0.75) let limbs reach the limits faster.
	/// </summary>
	public const float DefaultEndFeelOnset = 0.6f;
	/// <summary>Default <see cref="DampingRatio"/>.</summary>
	public const float DefaultDampingRatio = 1.25f;
	/// <summary>Default <see cref="FadeSeconds"/>.</summary>
	public const float DefaultFadeSeconds = 2f;

	/// <summary>
	/// Tone that <see cref="HumanJointAnatomy.TryGet"/> gives new joints. Owned by RuptureConfiguration, which sets it from the
	/// host-synchronized settings; joints already created keep the tone they were created with. Kept here rather than on
	/// HumanJointAnatomy so that setting it doesn't build the anatomy table.
	/// </summary>
	public static JointTone Current { get; set; } =
		new JointTone(DefaultFrequency, DefaultEndFeelFrequency, DefaultEndFeelOnset, DefaultDampingRatio, DefaultFadeSeconds);

	/// <summary>Natural frequency (rad/s) of the pull towards the neutral posture in the middle of a range.</summary>
	public readonly float Frequency;
	/// <summary>Natural frequency (rad/s) the pull rises to at a limit.</summary>
	public readonly float EndFeelFrequency;
	/// <summary>Fraction of the way from the range centre to a limit where the rise to <see cref="EndFeelFrequency"/> starts, below 1.</summary>
	public readonly float EndFeelOnset;
	/// <summary>Damping as a fraction of critical damping at the current frequency.</summary>
	public readonly float DampingRatio;
	/// <summary>
	/// Seconds after death over which the pull at <see cref="Frequency"/> eases out to nothing, so a corpse that is still
	/// propped up slumps instead of being held until it sleeps; 0 keeps the pull. The end-feel stays.
	/// </summary>
	public readonly float FadeSeconds;

	public JointTone(float frequency, float endFeelFrequency, float endFeelOnset, float dampingRatio, float fadeSeconds)
	{
		Frequency = frequency;
		EndFeelFrequency = endFeelFrequency;
		EndFeelOnset = endFeelOnset;
		DampingRatio = dampingRatio;
		FadeSeconds = fadeSeconds;
	}
}

/// <summary>
/// Frames, limits and tone of one anatomical joint of EFT's human corpse rig, ready for a PhysX D6 joint. The child and
/// connected frames coincide at the centre of the joint's range, so every range is symmetric: twist about the frame's X
/// axis, swing in an elliptical cone about Y and Z. Angles are radians; every limit is a hard stop. Tone pulls the joint
/// towards <see cref="Neutral"/> and stiffens towards the limits (end-feel).
/// </summary>
public readonly struct AnatomicalJointLimits
{
	/// <summary>Joint frame rotation in the child body (actor 0).</summary>
	public readonly Quaternion ChildFrame;
	/// <summary>Joint frame rotation in the connected body (actor 1).</summary>
	public readonly Quaternion ConnectedFrame;
	/// <summary>The child's rotation in the connected body's frame at the authored bind pose.</summary>
	public readonly Quaternion BindRelative;
	/// <summary>The child's rotation in the connected body's frame at the neutral posture the tone pulls towards.</summary>
	public readonly Quaternion Neutral;
	public readonly float TwistHalfRange, SwingY, SwingZ;
	/// <summary>Tone towards <see cref="Neutral"/>.</summary>
	public readonly JointTone Tone;

	public AnatomicalJointLimits(Quaternion childFrame, Quaternion connectedFrame, Quaternion bindRelative, Quaternion neutral,
		float twistHalfRange, float swingY, float swingZ, in JointTone tone)
	{
		ChildFrame = childFrame;
		ConnectedFrame = connectedFrame;
		BindRelative = bindRelative;
		Neutral = neutral;
		TwistHalfRange = twistHalfRange;
		SwingY = swingY;
		SwingZ = swingZ;
		Tone = tone;
	}

	/// <summary>The same joint with <paramref name="tone"/>.</summary>
	public AnatomicalJointLimits WithTone(in JointTone tone) =>
		new AnatomicalJointLimits(ChildFrame, ConnectedFrame, BindRelative, Neutral, TwistHalfRange, SwingY, SwingZ, tone);

	/// <summary>The child's rotation in the connected body's frame at the centre of every range, where the joint reads zero.</summary>
	public Quaternion CentreRelative => ConnectedFrame * Quaternion.Inverse(ChildFrame);

	/// <summary>Limit contact distance: up to 0.1 rad, and below half the narrowest half-range, so a limit engages before it is crossed.</summary>
	public float ContactDistance => Mathf.Min(0.1f, 0.49f * Mathf.Min(TwistHalfRange, Mathf.Min(SwingY, SwingZ)));
}

/// <summary>
/// Passive adult ranges of motion for the 11 joints of EFT's human corpse ragdoll (the CharacterJointSpawners of
/// PlayerSuperior.prefab, shared by every human and zombie corpse), replacing the authored Ragdoll Wizard limits.
/// </summary>
/// <remarks>
/// Ranges are anatomical: hinge flexion from a straight limb, hip and shoulder flexion and abduction from a limb hanging
/// straight down, trunk and neck angles from the bind pose (upright). They are fixed to the bind pose, not to the pose a body
/// died in, so every machine builds the same limits. Every limit is a hard stop: PhysX limit springs act only past a limit,
/// and at stiffnesses that keep a joint from wobbling they let impacts carry it 25° to 45° beyond its range. Resistance
/// inside the range comes from tone instead: a weak, damped pull towards the NASA-STD-3000 neutral body posture that rises
/// steeply over the last part of the way to each limit. Values and measurements: docs/research/ragdoll-anatomy.md.
/// </remarks>
public static class HumanJointAnatomy
{
	/// <summary>Ragdoll bodies and their bind-pose rotations in model space (+X right, +Y up, +Z forward), from PlayerSuperior.prefab (EFT 0.16.9.40743).</summary>
	private static readonly string[] BodyNames =
	{
		"Base HumanPelvis", "Base HumanSpine2", "Base HumanSpine3", "Base HumanHead",
		"Base HumanLUpperarm", "Base HumanLForearm1", "Base HumanRUpperarm", "Base HumanRForearm1",
		"Base HumanLThigh1", "Base HumanLCalf", "Base HumanRThigh1", "Base HumanRCalf"
	};

	private static readonly Quaternion[] BindRotations =
	{
		new Quaternion(0.499127017f, -0.500871527f, -0.499126927f, 0.500871487f),
		new Quaternion(0.446945464f, -0.559229624f, -0.439239927f, 0.542743279f),
		new Quaternion(0.536894154f, -0.454016296f, -0.538934815f, 0.463856805f),
		new Quaternion(0.499987847f, -0.499987756f, -0.500012085f, 0.500012312f),
		new Quaternion(0.465705802f, 0.424874277f, -0.0793647801f, 0.772205404f),
		new Quaternion(0.323373798f, 0.567020933f, -0.320981427f, 0.686212483f),
		new Quaternion(-0.0797755177f, 0.772217336f, 0.466880886f, 0.423483755f),
		new Quaternion(-0.322034696f, 0.685719973f, 0.324350025f, 0.56646168f),
		new Quaternion(0.45703692f, 0.505623965f, 0.427054677f, 0.594210369f),
		new Quaternion(0.582737867f, 0.347676872f, 0.569949476f, 0.463351881f),
		new Quaternion(0.427055526f, 0.594209516f, 0.457037982f, 0.505623291f),
		new Quaternion(0.570095412f, 0.463244102f, 0.582614901f, 0.347787291f)
	};

	private static readonly Dictionary<string, KeyValuePair<string, AnatomicalJointLimits>> Joints =
		new Dictionary<string, KeyValuePair<string, AnatomicalJointLimits>>();

	static HumanJointAnatomy()
	{
		// Neutral postures follow NASA-STD-3000's neutral body posture: neck 24° forward, shoulders flexed 36° and abducted
		// 49°, elbows at 122° (58° flexion), trunk-thigh 128° (52° hip flexion), knees at 133° (47° flexion); the trunk
		// is slightly rounded and the thighs slightly apart.
		// Trunk and neck: twist is forward flexion (negative = extension); swing Y is axial rotation, swing Z lateral bend.
		Trunk("Base HumanSpine2", "Base HumanPelvis", -20f, 45f, 12f, 20f, 5f);
		Trunk("Base HumanSpine3", "Base HumanSpine2", -20f, 40f, 30f, 20f, 5f);
		Trunk("Base HumanHead", "Base HumanSpine3", -55f, 50f, 70f, 40f, 24f);
		// Shoulders without a clavicle or scapula: the cone covers the combined shoulder girdle. Its centre and half-angles are
		// fitted so that a hanging arm reaches flexion -45 to 160 and abduction -30 to 150 in a pure plane.
		Ball("Base HumanLUpperarm", "Base HumanSpine3", -1f, 40.5f, 57f, 100.5f, 82f, 70f, 80f, 36f, 49f);
		Ball("Base HumanRUpperarm", "Base HumanSpine3", 1f, 40.5f, 57f, 100.5f, 82f, 70f, 80f, 36f, 49f);
		Hinge("Base HumanLForearm1", "Base HumanLUpperarm", Vector3.back, 0f, 145f, 58f);
		Hinge("Base HumanRForearm1", "Base HumanRUpperarm", Vector3.forward, 0f, 145f, 58f);
		// Hips, fitted the same way to flexion -20 to 115 and abduction -25 to 45.
		Ball("Base HumanLThigh1", "Base HumanPelvis", -1f, 47f, 15f, 69f, 41f, 40f, 45f, 52f, 10f);
		Ball("Base HumanRThigh1", "Base HumanPelvis", 1f, 47f, 15f, 69f, 41f, 40f, 45f, 52f, 10f);
		Hinge("Base HumanLCalf", "Base HumanLThigh1", Vector3.forward, -2f, 140f, 47f);
		Hinge("Base HumanRCalf", "Base HumanRThigh1", Vector3.forward, -2f, 140f, 47f);
	}

	/// <summary>
	/// The anatomical limits of the joint on <paramref name="child"/> with <see cref="JointTone.Current"/>, if it is one of the rig's
	/// joints and connects to <paramref name="connected"/>.
	/// </summary>
	public static bool TryGet(string child, string connected, out AnatomicalJointLimits limits)
	{
		if (child != null && Joints.TryGetValue(child, out KeyValuePair<string, AnatomicalJointLimits> entry) && entry.Key == connected)
		{
			limits = entry.Value.WithTone(JointTone.Current);
			return true;
		}
		limits = default;
		return false;
	}

	/// <summary>The bind-pose rotation of a rig body in model space.</summary>
	public static bool TryGetBindRotation(string body, out Quaternion rotation)
	{
		int index = Array.IndexOf(BodyNames, body);
		rotation = index >= 0 ? BindRotations[index] : Quaternion.identity;
		return index >= 0;
	}

	#region Joint kinds

	/// <summary>Spine or neck: flexion range about the model's right axis, symmetric axial rotation and lateral bend.</summary>
	private static void Trunk(string child, string parent, float extension, float flexion, float axial, float lateral, float neutralFlexion)
	{
		Vector3 flexAxis = Vector3.right;
		Quaternion centre = Quaternion.AngleAxis((extension + flexion) * 0.5f, flexAxis);
		Vector3 up = Vector3.ProjectOnPlane(centre * Bone(child), flexAxis).normalized;
		Add(child, parent, centre, Quaternion.AngleAxis(neutralFlexion, flexAxis), flexAxis, up, (flexion - extension) * 0.5f, axial, lateral);
	}

	/// <summary>
	/// Hip or shoulder: an elliptical swing cone about the limb, with axial rotation as twist. The cone's centre is the hanging
	/// limb flexed by <paramref name="centreFlexion"/>, then abducted by <paramref name="centreAbduction"/>; its half-angles
	/// are <paramref name="flexionHalf"/> in the flexion plane and <paramref name="abductionHalf"/> across it. An elliptical
	/// cone rounds the reach between its axes, so centre and half-angles are fitted to the anatomical reach in the pure
	/// flexion and abduction planes rather than taken as midpoints (scripts/Test-RagdollRig.ps1 checks the reach).
	/// <paramref name="side"/> is +1 for the right limb and -1 for the left. The neutral posture is the hanging limb flexed by
	/// <paramref name="neutralFlexion"/>, then abducted by <paramref name="neutralAbduction"/>.
	/// </summary>
	private static void Ball(string child, string parent, float side, float centreFlexion, float centreAbduction, float flexionHalf, float abductionHalf,
		float internalRotation, float externalRotation, float neutralFlexion, float neutralAbduction)
	{
		// Positive rotation about -X swings a hanging limb forward; about +Z (right) or -Z (left) it swings the limb outward.
		Vector3 flexAxis = Vector3.left;
		Vector3 abductionAxis = side > 0f ? Vector3.forward : Vector3.back;
		Vector3 direction = Quaternion.AngleAxis(centreAbduction, abductionAxis) * Quaternion.AngleAxis(centreFlexion, flexAxis) * Vector3.down;
		Vector3 neutral = Quaternion.AngleAxis(neutralAbduction, abductionAxis) * Quaternion.AngleAxis(neutralFlexion, flexAxis) * Vector3.down;
		// Positive rotation about a limb pointing away from the body turns the right limb's front inward and the left's outward.
		float axialCentre = side * (internalRotation - externalRotation) * 0.5f;
		Quaternion centre = Quaternion.AngleAxis(axialCentre, direction) * Quaternion.FromToRotation(Bone(child), direction);
		Vector3 swingY = Vector3.ProjectOnPlane(flexAxis, direction).normalized;
		Add(child, parent, centre, Quaternion.FromToRotation(Bone(child), neutral), direction, swingY, (internalRotation + externalRotation) * 0.5f,
			flexionHalf, abductionHalf);
	}

	/// <summary>
	/// Knee or elbow: flexion about EFT's authored hinge axis (<paramref name="localAxis"/>, in the child body), oriented so
	/// that a positive rotation flexes, with a few degrees of side play so the solver never fights a locked axis.
	/// </summary>
	private static void Hinge(string child, string parent, Vector3 localAxis, float extension, float flexion, float neutralFlexion)
	{
		const float SidePlay = 4f;
		Vector3 parentBone = Bone(parent), childBone = Bone(child);
		Vector3 hinge = BindRotation(child) * localAxis;
		// Both hinges are bent at bind (knee 32°, elbow 37°), which fixes the flexion side.
		float bindFlexion = Vector3.SignedAngle(Vector3.ProjectOnPlane(parentBone, hinge), Vector3.ProjectOnPlane(childBone, hinge), hinge);
		if (bindFlexion < 0f)
		{
			hinge = -hinge;
			bindFlexion = -bindFlexion;
		}
		Quaternion centre = Quaternion.AngleAxis((extension + flexion) * 0.5f - bindFlexion, hinge);
		Vector3 bone = Vector3.ProjectOnPlane(centre * childBone, hinge).normalized;
		Add(child, parent, centre, Quaternion.AngleAxis(neutralFlexion - bindFlexion, hinge), hinge, bone, (flexion - extension) * 0.5f,
			SidePlay, SidePlay);
	}

	#endregion

	/// <param name="centre">Child rotation from bind to the centre of the range, in model space with the parent at bind.</param>
	/// <param name="neutral">Child rotation from bind to the neutral posture, in model space with the parent at bind.</param>
	/// <param name="twist">Twist axis at the centre, in model space.</param>
	/// <param name="swingY">Swing Y axis at the centre, perpendicular to <paramref name="twist"/>.</param>
	private static void Add(string child, string parent, Quaternion centre, Quaternion neutral, Vector3 twist, Vector3 swingY, float twistHalf,
		float swingYHalf, float swingZHalf)
	{
		// Unity's LookRotation(Z, Y) has X = Y x Z, which is the twist axis because Z = X x Y.
		Quaternion frame = Quaternion.LookRotation(Vector3.Cross(twist, swingY), swingY);
		Quaternion childBind = BindRotation(child), parentBind = BindRotation(parent);
		AnatomicalJointLimits limits = new AnatomicalJointLimits(Quaternion.Inverse(centre * childBind) * frame, Quaternion.Inverse(parentBind) * frame,
			Quaternion.Inverse(parentBind) * childBind, Quaternion.Inverse(parentBind) * neutral * childBind,
			twistHalf * Mathf.Deg2Rad, swingYHalf * Mathf.Deg2Rad, swingZHalf * Mathf.Deg2Rad, default);
		Joints[child] = new KeyValuePair<string, AnatomicalJointLimits>(parent, limits);
	}

	private static Quaternion BindRotation(string body)
	{
		if (!TryGetBindRotation(body, out Quaternion rotation)) throw new KeyNotFoundException("Unknown ragdoll body " + body);
		return rotation;
	}

	/// <summary>Bind-pose bone direction in model space: every rig bone runs along its local -X axis.</summary>
	private static Vector3 Bone(string body) => BindRotation(body) * Vector3.left;
}
