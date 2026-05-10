using Godot;

/// <summary>
/// Jumpking-exakte Physik für Godot 4 .NET (C#)
///
/// Szenen-Setup:
///   CharacterBody2D
///     └─ CollisionShape2D  (CapsuleShape2D oder RectangleShape2D)
///     └─ Sprite2D / AnimatedSprite2D
///     └─ ChargeBar (optional, Node2D mit ProgressBar als Kind)
///
/// Input Map (Projekt → Eingabe):
///   "jump"       → Leertaste / Controller A
///   "move_left"  → A / Pfeiltaste Links
///   "move_right" → D / Pfeiltaste Rechts
/// </summary>
public partial class Player : CharacterBody2D
{
	// ── Tuning (exportiert → im Inspector anpassbar) ─────────────────────────

	[ExportGroup("Jump")]
	/// <summary>Minimale Sprungkraft bei sehr kurzem Ladevorgang (px/s vertikal)</summary>
	[Export] public float MinJumpVelocity   = 250f;
	/// <summary>Maximale Sprungkraft bei vollem Aufladen (px/s vertikal)</summary>
	[Export] public float MaxJumpVelocity   = 1180f;
	/// <summary>Maximale horizontale Geschwindigkeit bei vollem Aufladen</summary>
	[Export] public float MaxHorizontalVelocity = 1000f;
	/// <summary>Minimale horizontale Geschwindigkeit bei kurzem, aber gültigem Seitensprung</summary>
	[Export] public float MinHorizontalVelocity = 220f;
	/// <summary>Sekunden bis zur vollen Aufladung</summary>
	[Export] public float MaxChargeTime     = 1.15f;
	/// <summary>Minimale Ladezeit, damit ein Sprung ausgelöst wird</summary>
	[Export] public float MinChargeTime     = 0.04f;
	/// <summary>Form der vertikalen Charge-Kurve (1 = linear, &gt;1 = später stark)</summary>
	[Export] public float VerticalChargeExponent = 1.35f;
	/// <summary>Form der horizontalen Charge-Kurve (1 = linear, &gt;1 = später stark)</summary>
	[Export] public float HorizontalChargeExponent = 1.2f;

	[ExportGroup("Physics")]
	/// <summary>Schwerkraft in px/s². Jumpking fühlt sich schwerer an als Default.</summary>
	[Export] public float Gravity           = 2050f;
	/// <summary>Maximale Fallgeschwindigkeit (Terminal Velocity)</summary>
	[Export] public float MaxFallSpeed      = 1650f;
	/// <summary>Wind-Offset pro Sekunde (positiv = nach rechts). Wird von außen gesetzt.</summary>
	[Export] public float WindForce         = 0f;
	/// <summary>Minimale seitliche Aufprallgeschwindigkeit für einen Wandabpraller.</summary>
	[Export] public float WallBounceMinImpactSpeed = 300f;
	/// <summary>Wie stark der seitliche Impuls beim Abprall erhalten bleibt (0..1).</summary>
	[Export] public float WallBounceHorizontalFactor = 0.52f;
	/// <summary>Vertikaler Dämpfungsfaktor beim Wandabprall (1 = unverändert).</summary>
	[Export] public float WallBounceVerticalFactor = 0.88f;

	[ExportGroup("Feel")]
	/// <summary>Coyote-Time: Sekunden nach Verlassen einer Kante, wo noch gesprungen werden kann</summary>
	[Export] public float CoyoteTime        = 0f;   // In Original-Jumpking: 0 (kein Coyote)
	/// <summary>Horizontales Abbremsen beim Landen (0 = sofortiger Stopp wie Original)</summary>
	[Export] public float LandingFriction   = 0f;
	/// <summary>Bodengeschwindigkeit ohne Aufladung (nur kleine Positionierung wie in Jump King).</summary>
	[Export] public float GroundMoveSpeed   = 150f;
	/// <summary>Sichtbare Weltbreite der Kamera. Kleiner = stärker reingezoomt.</summary>
	[Export] public float CameraVisibleWidth = 650f;
	/// <summary>Wenn aktiv, folgt die Kamera nur vertikal (Jump-King-Style).</summary>
	[Export] public bool CameraVerticalOnly = true;
	/// <summary>Fixe Welt-X Position für die Kamera, wenn nur vertikal gefolgt wird.</summary>
	[Export] public float CameraFixedX = 10f;

	[ExportGroup("Animation")]
	[Export] public bool UseCharacterAnimations = true;
	[Export] public NodePath AnimatedSpritePath = "AnimatedSprite2D";
	[Export] public string IdleAnimation = "idle";
	[Export] public string WalkAnimation = "run";
	[Export] public string CrouchStartAnimation = "crouch_transition";
	[Export] public string CrouchHoldAnimation = "crouch";
	[Export] public string CrouchLandAnimation = "crouch_transition";
	[Export] public string JumpAnimation = "jump";
	[Export] public string FallAnimation = "fall";
	[Export] public float CrouchStartDuration = 0.08f;
	[Export] public float CrouchLandDuration = 0.1f;

	// ── Interner Zustand ──────────────────────────────────────────────────────

	private enum State { Idle, Charging, Airborne }
	private State _state = State.Idle;

	private float _horizontalChargeTime = 0f;
	private float _chargeTime  = 0f;
	private float _jumpDirX    = 0f;   // Richtung beim Absprung (-1 / 0 / +1)
	private Vector2 _vel       = Vector2.Zero;
	private float _coyoteTimer = 0f;

	// Optionale Referenz auf Lade-Anzeige
	private ProgressBar _chargeBar;
	private Camera2D _camera;
	private AnimatedSprite2D _animatedSprite;
	private float _landingCrouchTimer = 0f;
	private float _crouchStartTimer = 0f;
	private bool _wasChargingLastFrame = false;

	// ── Godot-Lifecycle ───────────────────────────────────────────────────────

	public override void _Ready()
	{
		// Versuche eine ProgressBar namens "ChargeBar" zu finden (optional)
		_chargeBar = GetNodeOrNull<ProgressBar>("ChargeBar");
		if (_chargeBar != null) _chargeBar.Visible = false;

		_camera = GetNodeOrNull<Camera2D>("Camera2D");
		ApplyCameraFraming();
		_animatedSprite = GetNodeOrNull<AnimatedSprite2D>(AnimatedSpritePath);
		if (_animatedSprite == null)
			_animatedSprite = GetNodeOrNull<AnimatedSprite2D>("AnimatedSprite2D");
	}

	public override void _PhysicsProcess(double delta)
	{
		float dt = (float)delta;

		switch (_state)
		{
			case State.Idle:
			case State.Charging:
				ProcessGround(dt);
				break;

			case State.Airborne:
				ProcessAir(dt);
				break;
		}

		// Velocity ans CharacterBody2D übergeben und bewegen
		Velocity = _vel;
		MoveAndSlide();

		// MoveAndSlide verändert Velocity (z.B. auf Schrägen) → zurücklesen
		Vector2 preCollisionVelocity = _vel;
		_vel = Velocity;

		if (_state == State.Airborne)
			ApplyWallBounce(preCollisionVelocity);

		// Landungscheck: waren wir in der Luft und berühren jetzt den Boden?
		if (_state == State.Airborne && IsOnFloor())
			Land();

		ApplyCameraAxisLock();
		UpdateCharacterAnimation(dt);
	}

	// ── Zustandslogik ─────────────────────────────────────────────────────────

	/// <summary>Am Boden: Aufladung steuern, Sprite ausrichten.</summary>
	private void ProcessGround(float dt)
	{
		if (!IsOnFloor())
		{
			// Optionaler Coyote-Puffer. In Jump King selbst i.d.R. 0.
			if (CoyoteTime > 0f && _coyoteTimer < CoyoteTime)
				_coyoteTimer += dt;
			else
				_state = State.Airborne;
			return;
		}

		_coyoteTimer = 0f;
		_vel.Y = 2f; // Leicht nach unten drücken, um Bodenkontakt stabil zu halten.

		if (Input.IsActionJustReleased("jump") && _state == State.Charging)
		{
			if (_chargeTime >= MinChargeTime)
				LaunchJump();
			else
				ResetCharge();
			return;
		}

		if (Input.IsActionPressed("jump"))
		{
			_state = State.Charging;
			_chargeTime = Mathf.Min(_chargeTime + dt, MaxChargeTime);
			_vel.X = 0f;

			float dir = Input.GetAxis("move_left", "move_right");
			if (Mathf.Abs(dir) > 0.01f)
			{
				_jumpDirX = Mathf.Sign(dir);
				_horizontalChargeTime = Mathf.Min(_horizontalChargeTime + dt, MaxChargeTime);
			}
			else
			{
				// Lasse horizontalen Charge-Anteil auslaufen, wenn Richtung losgelassen wird.
				_horizontalChargeTime = Mathf.Max(_horizontalChargeTime - dt * 2f, 0f);
				if (_horizontalChargeTime <= 0f) _jumpDirX = 0f;
			}

			ShowChargeBar(_chargeTime / MaxChargeTime);
		}
		else
		{
			float moveDir = Input.GetAxis("move_left", "move_right");
			if (Mathf.Abs(moveDir) > 0.01f)
				_vel.X = moveDir * GroundMoveSpeed;
			else if (LandingFriction <= 0f)
				_vel.X = 0f;
			else
				_vel.X = Mathf.MoveToward(_vel.X, 0f, LandingFriction * dt);

			_state = State.Idle;
		}
	}
	/// <summary>In der Luft: nur Schwerkraft + Wind, KEIN Spielereinfluss.</summary>
	private void ProcessAir(float dt)
	{
		// Schwerkraft
		_vel.Y = Mathf.Min(_vel.Y + Gravity * dt, MaxFallSpeed);

		// Wind (horizontal drift, wie im Original)
		_vel.X += WindForce * dt;
	}

	/// <summary>Sprung mit aktueller Aufladung abfeuern.</summary>
	private void LaunchJump()
	{
		float verticalCharge = Mathf.Clamp(_chargeTime / MaxChargeTime, 0f, 1f);
		float horizontalCharge = Mathf.Clamp(_horizontalChargeTime / MaxChargeTime, 0f, 1f);
		float verticalCurve = Mathf.Pow(verticalCharge, Mathf.Max(0.01f, VerticalChargeExponent));
		float horizontalCurve = Mathf.Pow(horizontalCharge, Mathf.Max(0.01f, HorizontalChargeExponent));

		_vel.Y = -Mathf.Lerp(MinJumpVelocity, MaxJumpVelocity, verticalCurve);

		// Jump-King-ähnlich: horizontaler Impuls nur, wenn Richtung geladen wurde.
		// Effektive Stärke koppelt horizontalen Charge-Anteil an vertikalen Charge.
		if (_jumpDirX != 0f && horizontalCharge > 0f)
		{
			float effectiveHorizontal = verticalCurve * horizontalCurve;
			float launchX = Mathf.Lerp(MinHorizontalVelocity, MaxHorizontalVelocity, effectiveHorizontal);
			_vel.X = _jumpDirX * launchX;
		}
		else
		{
			_vel.X = 0f;
		}

		_state = State.Airborne;
		ClearChargeState();
		HideChargeBar();
	}
	/// <summary>Aufprall auf den Boden.</summary>
	private void Land()
	{
		_vel.Y = 0f;
		_state = State.Idle;
		_landingCrouchTimer = CrouchLandDuration;
		_crouchStartTimer = 0f;
		_wasChargingLastFrame = false;
	}
	
	private void ResetCharge()
	{
		ClearChargeState();
		_state = State.Idle;
		HideChargeBar();
	}

	private void ClearChargeState()
	{
		_chargeTime = 0f;
		_horizontalChargeTime = 0f;
		_jumpDirX = 0f;
	}

	// ── Charge-Bar Helpers ────────────────────────────────────────────────────

	private void ShowChargeBar(float value)
	{
		if (_chargeBar == null) return;
		_chargeBar.Visible = true;
		_chargeBar.Value   = value * 100.0;
	}

	private void HideChargeBar()
	{
		if (_chargeBar == null) return;
		_chargeBar.Visible = false;
	}

	private void ApplyCameraFraming()
	{
		if (_camera == null) return;
		if (CameraVisibleWidth <= 0f) return;

		Vector2 viewportSize = GetViewportRect().Size;
		if (viewportSize.X <= 0f) return;

		// Godot Camera2D: kleinere Zoom-Werte => weiter raus, größere => näher ran.
		// Für feste sichtbare Weltbreite gilt daher:
		// sichtbare Breite = ViewportBreite / Zoom.X  =>  Zoom.X = ViewportBreite / sichtbare Breite.
		float zoom = viewportSize.X / CameraVisibleWidth;
		_camera.Zoom = new Vector2(zoom, zoom);
	}

	private void ApplyCameraAxisLock()
	{
		if (_camera == null || !CameraVerticalOnly) return;

		Vector2 camPos = _camera.GlobalPosition;
		camPos.X = CameraFixedX;
		_camera.GlobalPosition = camPos;
	}

	private void ApplyWallBounce(Vector2 preCollisionVelocity)
	{
		if (GetSlideCollisionCount() == 0) return;
		if (Mathf.Abs(preCollisionVelocity.X) < WallBounceMinImpactSpeed) return;

		for (int i = 0; i < GetSlideCollisionCount(); i++)
		{
			KinematicCollision2D collision = GetSlideCollision(i);
			Vector2 normal = collision.GetNormal();

			// Nur auf nahezu vertikale Wände reagieren.
			if (Mathf.Abs(normal.X) < 0.85f) continue;

			// Nur bouncen, wenn wir in die Wand hinein geflogen sind.
			if (Mathf.Sign(preCollisionVelocity.X) == Mathf.Sign(normal.X)) continue;

			float bouncedX = -preCollisionVelocity.X * WallBounceHorizontalFactor;
			_vel.X = bouncedX;
			_vel.Y *= WallBounceVerticalFactor;
			return;
		}
	}

	private void UpdateCharacterAnimation(float dt)
	{
		if (!UseCharacterAnimations || _animatedSprite == null) return;

		float moveDir = Input.GetAxis("move_left", "move_right");
		if (Mathf.Abs(moveDir) > 0.01f)
			_animatedSprite.FlipH = moveDir < 0f;

		bool isCharging = _state == State.Charging;
		if (isCharging && !_wasChargingLastFrame)
			_crouchStartTimer = CrouchStartDuration;
		_wasChargingLastFrame = isCharging;

		if (_landingCrouchTimer > 0f)
		{
			_landingCrouchTimer -= dt;
			if (!TryPlayAnimation(CrouchLandAnimation))
				TryPlayAnimation(CrouchHoldAnimation);
			return;
		}

		if (isCharging)
		{
			if (_crouchStartTimer > 0f)
			{
				_crouchStartTimer -= dt;
				if (!TryPlayAnimation(CrouchStartAnimation))
					TryPlayAnimation(CrouchHoldAnimation);
			}
			else
			{
				TryPlayAnimation(CrouchHoldAnimation);
			}
			return;
		}

		if (_state == State.Airborne)
		{
			bool isFalling = _vel.Y > 0f;
			if (isFalling)
			{
				if (!TryPlayAnimation(FallAnimation))
					TryPlayAnimation(JumpAnimation);
			}
			else
			{
				if (!TryPlayAnimation(JumpAnimation))
					TryPlayAnimation(FallAnimation);
			}
			return;
		}

		if (_crouchStartTimer > 0f)
			_crouchStartTimer = Mathf.Max(0f, _crouchStartTimer - dt);

		if (Mathf.Abs(moveDir) > 0.01f)
			TryPlayAnimation(WalkAnimation);
		else
			TryPlayAnimation(IdleAnimation);
	}

	private bool TryPlayAnimation(string animationName)
	{
		if (string.IsNullOrWhiteSpace(animationName)) return false;
		if (_animatedSprite.SpriteFrames == null) return false;
		if (!_animatedSprite.SpriteFrames.HasAnimation(animationName)) return false;

		if (_animatedSprite.Animation != animationName || !_animatedSprite.IsPlaying())
			_animatedSprite.Play(animationName);

		return true;
	}

	// ── Öffentliche API für externe Systeme ───────────────────────────────────

	/// <summary>Wind von außen setzen (z.B. LevelManager).</summary>
	public void SetWind(float windPxPerSec) => WindForce = windPxPerSec;

	/// <summary>Ist der Spieler gerade in der Luft?</summary>
	public bool IsAirborne => _state == State.Airborne;

	/// <summary>Aktuelle Aufladung 0..1 (0 = keine, 1 = voll).</summary>
	public float ChargeRatio => _chargeTime / MaxChargeTime;

	/// <summary>Spieler teleportieren (z.B. beim Fallen auf Start-Position).</summary>
	public void Respawn(Vector2 position)
	{
		GlobalPosition = position;
		_vel           = Vector2.Zero;
		_state         = State.Idle;
		ResetCharge();
	}
}
