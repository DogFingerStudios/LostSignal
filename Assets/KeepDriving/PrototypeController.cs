using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace KeepDriving
{
    public sealed class PrototypeController : MonoBehaviour
    {
        public TerrainStream terrainStream;
        [SerializeField] private LoadingScreen loadingScreen;
        [SerializeField] private MissionManager missionManager;

        public CharacterController player;
        [SerializeField] private BatteryItemEntity batteryPrefab;
        private PlayerEntity inventoryOwner;
        private readonly InventoryPanel inventoryPanel = new();
        private readonly List<YanorraMap.Point> pendingBatteries = new();
        private PlayerFootsteps footsteps;
        public Renderer playerVisual;
        [SerializeField] GameObject walkingCharacterPrefab;
        [SerializeField] RuntimeAnimatorController walkingAnimatorController;
        [SerializeField] AnimationClip seatedDriverPose;
        [SerializeField] Vector3 driverHeadPosition = new Vector3(-.48f, 1.14f, 1.24f);
        Animator walkingAnimator;
        int walkingState;
        const float JumpLandingDuration = .22f;
        static readonly HumanBodyBones[] JumpJoints =
        {
            HumanBodyBones.Spine, HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm,
            HumanBodyBones.LeftLowerArm, HumanBodyBones.RightLowerArm,
            HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg,
            HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg,
            HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot
        };
        readonly Transform[] jumpBones = new Transform[JumpJoints.Length];
        readonly Quaternion[] jumpBaseRotations = new Quaternion[JumpJoints.Length];
        Transform jumpHips;
        Vector3 jumpBaseHipPosition;
        bool jumpPoseApplied, jumpInFlight, jumpHadLift;
        float jumpElapsed, jumpLanding;
        bool movingJump, leftJumpLead;
        static readonly int IdleState = Animator.StringToHash("Base Layer.Idle");
        static readonly int WalkState = Animator.StringToHash("Base Layer.Walk");
        static readonly int RunState = Animator.StringToHash("Base Layer.Run");
        [SerializeField] Rigidbody workTruckPrefab;
        [System.NonSerialized] public Rigidbody car;
        public Camera view;
        [SerializeField, Tooltip("Third-person walking zoom limits in meters: X is nearest, Y is farthest.")]
        private Vector2 walkingCameraZoomRange = new Vector2(3.5f, 7f);
        [SerializeField, Tooltip("Third-person driving zoom limits in meters: X is nearest, Y is farthest.")]
        private Vector2 drivingCameraZoomRange = new Vector2(6f, 11f);
        private float walkingCameraDistance = 4f;
        private float drivingCameraDistance = 7f;
        private const float CameraZoomStep = .5f;
        [System.NonSerialized] public AudioSource horn;
        [SerializeField] AudioClip tyreSkidClip;
        AudioSource tyreSkid;
        AudioClip generatedTyreSkid;
        float tyreSlip;
        bool driving, thirdPerson;
        internal bool IsInTruckCab => driving && !thirdPerson;
        internal Rigidbody DrivenTruck => driving ? car : null;
        float yaw, pitch, verticalSpeed;
        float carVerticalSpeed, steering, bodyPitch, bodyRoll;
        float lastDrivingLook;
        bool carGrounded = true;
        private Rigidbody snowTrackTruck;
        private Vector2 lastSnowTrackPosition;
        sealed class WorkTruck
        {
            public Rigidbody Body;
            public BoxCollider Box;
            public Vector3[] TireContacts;
            public WheelVisual[] Wheels = System.Array.Empty<WheelVisual>();
            public YanorraMap.Point? Site;
            public bool WaitingForTerrain;
        }

        sealed class WheelVisual
        {
            const float MaxSteeringAngle = 35f;

            readonly Transform wheel;
            readonly Quaternion restRotation;
            readonly Vector3 centerOffset;
            readonly Vector3 axleCenter;
            readonly float radius;
            readonly bool steers;
            float spinAngle;

            public WheelVisual(MeshFilter mesh, bool steers)
            {
                wheel = mesh.transform;
                restRotation = wheel.localRotation;
                Bounds bounds = mesh.sharedMesh.bounds;
                centerOffset = Vector3.Scale(bounds.center, wheel.localScale);
                axleCenter = wheel.localPosition + restRotation * centerOffset;
                radius = Mathf.Max(.01f, wheel.TransformVector(Vector3.up * bounds.extents.y).magnitude);
                this.steers = steers;
            }

            public void UpdatePose(float distance, float steering)
            {
                spinAngle = (spinAngle + distance / radius * Mathf.Rad2Deg) % 360f;
                Quaternion steerRotation = Quaternion.AngleAxis(steers ? steering * MaxSteeringAngle : 0f, Vector3.up);
                Quaternion spinRotation = Quaternion.AngleAxis(spinAngle, Vector3.right);
                // Use the model's axle direction for both front wheels, including the mirrored one.
                wheel.localRotation = steerRotation * spinRotation * restRotation;
                wheel.localPosition = axleCenter - wheel.localRotation * centerOffset;
            }
        }

        readonly List<WorkTruck> workTrucks = new();
        WorkTruck activeTruck;
        Transform carBody;
        CarMotion carMotion;
        CarAudio carAudio;
        float engineLoad;
        bool boosting, onPavement;
        const float WalkSpeed = 5f;
        readonly Collider[] exitHits = new Collider[16];
        readonly RaycastHit[] groundHits = new RaycastHit[32];
        const float TireGroundGap = .01f;
        int treeTrunkMask;
        BoxCollider carBox;
        const float TreeContactGap = .02f;
        readonly RaycastHit[] cameraHits = new RaycastHit[32];
        Vector3 carVelocity;
        GameObject seatedCharacter;
        Renderer[] seatedHeadRenderers;
        Renderer seatedDriver, seatedTorso;
        TrailRenderer[] skidMarks;
        Material skidMaterial;
        FieldReceiverUI fieldReceiver;
        RuntimeSettingsPanel runtimeSettings;
        float timeScaleBeforePause;
        FieldPagerUI fieldPager => FieldPagerManager.Instance?.UI;
        TerminalScreen terminalScreen;
        Terminal activeTerminal;
        [SerializeField] Minimap minimap;
        WorldMap worldMap;
        bool skidding;
        bool ShiftHeld => Keyboard.current != null && (Keyboard.current.leftShiftKey.isPressed || Keyboard.current.rightShiftKey.isPressed);

        void Start()
        {
            treeTrunkMask = LayerMask.GetMask("Tree Trunks");
            footsteps = player.GetComponent<PlayerFootsteps>();
            inventoryOwner = player.GetComponent<PlayerEntity>();
            if (terrainStream)
            {
                worldMap = terrainStream.GetComponent<WorldMap>();
                if (!minimap) minimap = terrainStream.GetComponent<Minimap>();
            }
            if (terrainStream && terrainStream.HasSource)
            {
                if (terrainStream.WorkTruckSites.Count > 0 && !workTruckPrefab)
                    Debug.LogError("Assign the WorkTruck prefab on the Prototype Controller.", this);
                if (workTruckPrefab)
                {
                    Physics.SyncTransforms();
                    foreach (var site in terrainStream.WorkTruckSites)
                    {
                        bool ready = terrainStream.GetVehicleSpawn(site, out var position);
                        var truck = SpawnWorkTruck(position, Quaternion.Euler(0f, site.Heading, 0f));
                        truck.Site = site;
                        if (truck.Body.TryGetComponent(out WorkTruckItemEntity entity))
                        {
                            entity.ApplyPlacement(site);
                        }
                        truck.WaitingForTerrain = !ready;
                        if (ready) PlaceTruckOnGround(truck, position, truck.Body.rotation);
                    }
                }
                if (batteryPrefab)
                {
                    pendingBatteries.AddRange(terrainStream.BatteryEntities);
                }
                else if (terrainStream.BatteryEntities.Count > 0)
                {
                    Debug.LogError("Assign the Battery prefab on the Prototype Controller.", this);
                }

                yaw = terrainStream.SpawnHeading;
                player.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
                PlacePlayerAtSpawn();
            }
            InitializeWalkingCharacter();
            LockCursor(); UpdateVisibility();
        }
        WorkTruck SpawnWorkTruck(Vector3 position, Quaternion rotation)
        {
            var body = Instantiate(workTruckPrefab, position, rotation);
            if (body.TryGetComponent(out MapMarker marker))
            {
                if (worldMap) worldMap.TrackMarker(marker);
                if (minimap) minimap.TrackMarker(marker);
            }
            var truck = new WorkTruck
            {
                Body = body,
                Box = body.GetComponent<BoxCollider>()
            };
            truck.TireContacts = InitializeWheels(truck);
            workTrucks.Add(truck);
            return truck;
        }

        static Vector3[] InitializeWheels(WorkTruck truck)
        {
            Transform root = truck.Body.transform;
            var model = root.Find("Rectangle Body/ZIL model");
            var frontLeft = model ? model.Find("Truck_Wheel_FL")?.GetComponent<MeshFilter>() : null;
            var frontRight = model ? model.Find("Truck_Wheel_FR")?.GetComponent<MeshFilter>() : null;
            var rear = model ? model.Find("Truck_Wheel_AR")?.GetComponent<MeshFilter>() : null;
            if (!frontLeft || !frontRight || !rear || !frontLeft.sharedMesh || !frontRight.sharedMesh || !rear.sharedMesh)
                return new Vector3[]
                {
                    new(-.9f, -.74f, 2.22f), new(.9f, -.74f, 2.22f),
                    new(-.9f, -.74f, -1.58f), new(.9f, -.74f, -1.58f)
                };

            truck.Wheels = new WheelVisual[]
            {
                new(frontLeft, true), new(frontRight, true), new(rear, false)
            };

            // The rear mesh contains both tire sets. Sample the middle of each half.
            return new Vector3[]
            {
                TireContact(root, frontLeft, 0f),
                TireContact(root, frontRight, 0f),
                TireContact(root, rear, -.25f),
                TireContact(root, rear, .25f)
            };
        }

        static Vector3 TireContact(Transform root, MeshFilter tire, float lateralFraction)
        {
            Bounds bounds = tire.sharedMesh.bounds;
            Vector3 tread = bounds.center;
            tread.x += bounds.size.x * lateralFraction;
            tread.y = bounds.min.y;
            return root.InverseTransformPoint(tire.transform.TransformPoint(tread));
        }

        void PlaceTruckOnGround(WorkTruck truck, Vector3 position, Quaternion heading)
        {
            if (GroundPose(truck, position, heading, 1f, out float height, out Quaternion rotation))
            {
                position.y = height;
                heading = rotation;
            }
            truck.Body.position = position;
            truck.Body.rotation = heading;
        }

        void SelectWorkTruck(WorkTruck truck)
        {
            if (activeTruck == truck) return;
            if (activeTruck != null)
                foreach (var wheel in activeTruck.Wheels)
                    wheel.UpdatePose(0f, 0f);
            if (carAudio) carAudio.enabled = false;
            if (tyreSkid)
            {
                tyreSkid.Stop();
                Destroy(tyreSkid);
            }
            if (seatedCharacter) Destroy(seatedCharacter);
            if (seatedDriver) Destroy(seatedDriver.gameObject);
            if (seatedTorso) Destroy(seatedTorso.gameObject);
            seatedCharacter = null;
            seatedDriver = null;
            seatedTorso = null;
            tyreSlip = 0f;
            bodyPitch = bodyRoll = 0f;
            carVelocity = Vector3.zero;
            carVerticalSpeed = steering = 0f;
            carGrounded = true;
            activeTruck = truck;
            car = truck.Body;

            InitializeCarMotion();
            carBox = truck.Box;
            car.isKinematic = true;
            carBody = car.transform.Find("Rectangle Body");
            horn = car.GetComponent<AudioSource>();
            carAudio = car.GetComponent<CarAudio>();
            if (carAudio) carAudio.enabled = true;
            tyreSkid = car.gameObject.AddComponent<AudioSource>();
            if (carAudio && carAudio.SfxGroup)
            {
                if (horn) horn.outputAudioMixerGroup = carAudio.SfxGroup;
                tyreSkid.outputAudioMixerGroup = carAudio.SfxGroup;
            }
            tyreSkid.playOnAwake = false;
            tyreSkid.loop = true;
            if (!tyreSkidClip && !generatedTyreSkid) generatedTyreSkid = CreateTyreSkidClip();
            tyreSkid.clip = tyreSkidClip ? tyreSkidClip : generatedTyreSkid;
            tyreSkid.volume = 0f;
            car.interpolation = RigidbodyInterpolation.Interpolate;
        }

        void LockCursor() { Cursor.lockState = CursorLockMode.Locked; Cursor.visible = false; }
        void OnApplicationFocus(bool focus)
        {
            if (!focus) return;
            if (ModalOpen)
            {
                UnlockCursor();
                if (terminalScreen?.IsOpen == true) terminalScreen.FocusCommand();
            }
            else LockCursor();
        }

        static void UnlockCursor() { Cursor.lockState = CursorLockMode.None; Cursor.visible = true; }

        void Update()
        {
            RestoreJumpPose();
            if (terrainStream) terrainStream.Pump(driving ? car.position : player.transform.position);
            bool settledTruck = false;
            foreach (var truck in workTrucks)
            {
                if (!truck.Body || !truck.WaitingForTerrain || !truck.Site.HasValue) continue;
                if (!terrainStream.GetVehicleSpawn(truck.Site.Value, out var position)) continue;
                if (!settledTruck) Physics.SyncTransforms();
                PlaceTruckOnGround(truck, position, Quaternion.Euler(0f, truck.Site.Value.Heading, 0f));
                truck.WaitingForTerrain = false;
                settledTruck = true;
            }
            if (settledTruck) Physics.SyncTransforms();
            bool waitingForTerrain = WaitingForTerrain;
            if (loadingScreen)
                loadingScreen.ShowProgress(waitingForTerrain, terrainStream ? terrainStream.InitialTilesLoaded : 0,
                    terrainStream ? terrainStream.InitialTilesRequired : 0);
            if (waitingForTerrain) return;
            PlaceMapBatteries();
            
            var keys = Keyboard.current;
            if (inventoryPanel.IsOpen)
            {
                if (keys?.bKey.wasPressedThisFrame == true || keys?.escapeKey.wasPressedThisFrame == true)
                {
                    CloseInventory();
                }

                return;
            }

            if (runtimeSettings?.IsOpen == true)
            {
                if (keys?.escapeKey.wasPressedThisFrame == true) CloseRuntimeSettings();
                return;
            }
            int zoom = (keys?.equalsKey.wasPressedThisFrame == true ? 1 : 0)
                - (keys?.minusKey.wasPressedThisFrame == true ? 1 : 0);
            if (fieldPager?.IsOpen == true)
            {
                if (keys?.pKey.wasPressedThisFrame == true || keys?.escapeKey.wasPressedThisFrame == true)
                {
                    fieldPager.Close();
                    LockCursor();
                }
                return;
            }
            if (terminalScreen?.IsOpen == true)
            {
                if (!activeTerminal || !activeTerminal.isActiveAndEnabled || keys?.escapeKey.wasPressedThisFrame == true)
                    CloseTerminal();
                return;
            }
            if (fieldReceiver?.IsOpen == true)
            {
                if (keys != null && (keys.iKey.wasPressedThisFrame || keys.escapeKey.wasPressedThisFrame))
                {
                    fieldReceiver.Close();
                    LockCursor();
                }
                return;
            }
            if (worldMap && worldMap.IsOpen)
            {
                if (keys != null && (keys.mKey.wasPressedThisFrame || keys.escapeKey.wasPressedThisFrame))
                {
                    worldMap.Close();
                    LockCursor();
                }
                else
                {
                    var mapMouse = Mouse.current;
                    Vector2 pointer = mapMouse?.position.ReadValue() ?? Vector2.zero;
                    pointer.y = Screen.height - pointer.y;
                    float scroll = mapMouse?.scroll.ReadValue().y ?? 0f;
                    int wheelZoom = scroll > 0f ? 1 : scroll < 0f ? -1 : 0;
                    worldMap.Navigate(pointer, mapMouse?.leftButton.wasPressedThisFrame == true,
                        mapMouse?.leftButton.isPressed == true, wheelZoom != 0 ? wheelZoom : zoom);
                }
                return;
            }
            if (keys?.pKey.wasPressedThisFrame == true && fieldPager != null)
            {
                fieldPager.Open();
                if (horn && horn.isPlaying) horn.Stop();
                if (footsteps) footsteps.Stop();
                UnlockCursor();
                return;
            }
            if (keys != null && keys.iKey.wasPressedThisFrame)
            {
                fieldReceiver ??= new FieldReceiverUI(transform);
                fieldReceiver.Open();
                if (horn && horn.isPlaying) horn.Stop();
                UnlockCursor();
                return;
            }
            if (keys?.mKey.wasPressedThisFrame == true && worldMap && worldMap.TryOpen(driving ? car.position : player.transform.position))
            {
                if (horn && horn.isPlaying) horn.Stop();
                UnlockCursor();
                return;
            }

            if (inventoryOwner && keys?.bKey.wasPressedThisFrame == true)
            {
                inventoryPanel.Toggle();
                if (horn && horn.isPlaying)
                {
                    horn.Stop();
                }

                if (footsteps)
                {
                    footsteps.Stop();
                }

                UnlockCursor();
                return;
            }

            if (inventoryOwner && !driving && keys?.fKey.wasPressedThisFrame == true)
            {
                PickUpNearbyItem();
            }

            var mouse = Mouse.current;
            if (keys == null) return;
            if (keys.escapeKey.wasPressedThisFrame)
            {
                OpenPauseMenu();
                return;
            }

            if (keys.backquoteKey.wasPressedThisFrame && !driving) 
            { 
                thirdPerson = !thirdPerson; UpdateVisibility(); 
            }
            
            if (!driving && keys.eKey.wasPressedThisFrame)
            {
                var terminal = Terminal.FindNearby(player.transform.position);
                if (terminal)
                {
                    OpenTerminal(terminal);
                    return;
                }
            }

            if (zoom != 0 && minimap) minimap.Zoom(zoom);

            if (thirdPerson && mouse != null)
            {
                float scroll = mouse.scroll.ReadValue().y;
                if (scroll != 0f)
                {
                    float adjustment = Mathf.Sign(scroll) * CameraZoomStep;
                    if (driving)
                        drivingCameraDistance = ClampCameraDistance(drivingCameraDistance - adjustment, drivingCameraZoomRange);
                    else
                        walkingCameraDistance = ClampCameraDistance(walkingCameraDistance - adjustment, walkingCameraZoomRange);
                }
            }

            Vector2 look = mouse != null ? mouse.delta.ReadValue() * .12f : Vector2.zero;
            if (driving && look.sqrMagnitude > 0f) lastDrivingLook = Time.unscaledTime;
            yaw += look.x;
            pitch = Mathf.Clamp(pitch - look.y, -75f, 75f);
            if (keys.eKey.wasPressedThisFrame)
            {
                if (driving) TryExit();
                else if (NearCar()) Enter();
            }
            if (!driving)
            {
                Quaternion viewHeading = Quaternion.Euler(0f, yaw, 0f);
                Vector2 input = ReadMovement();
                Vector3 movement = viewHeading * new Vector3(input.x, 0f, input.y);
                if (!thirdPerson)
                    player.transform.rotation = viewHeading;
                else if (movement.sqrMagnitude > 0f)
                    player.transform.rotation = Quaternion.LookRotation(movement);
                if (player.isGrounded && verticalSpeed < 0) verticalSpeed = -2;
                bool startedJump = player.isGrounded && keys.spaceKey.wasPressedThisFrame;
                if (startedJump)
                {
                    verticalSpeed = Mathf.Sqrt(2f * 1.25f * 20f);
                    jumpInFlight = true;
                    jumpHadLift = false;
                    movingJump = movement.sqrMagnitude > .01f;
                    leftJumpLead = !jumpBones[7] || !jumpBones[8]
                        || Vector3.Dot(jumpBones[7].position - jumpBones[8].position, player.transform.forward) >= 0f;
                    jumpElapsed = jumpLanding = 0f;
                }
                verticalSpeed -= 20f * Time.deltaTime;
                bool running = ShiftHeld;
                Vector3 beforeMove = player.transform.position;
                player.Move((movement * (running ? WalkSpeed * 1.65f : WalkSpeed) + Vector3.up * verticalSpeed) * Time.deltaTime);
                Vector3 displacement = player.transform.position - beforeMove;
                jumpLanding = Mathf.Max(0f, jumpLanding - Time.deltaTime);
                if (jumpInFlight)
                {
                    jumpElapsed += Time.deltaTime;
                    jumpHadLift |= !player.isGrounded;
                    if (player.isGrounded && !startedJump && (jumpHadLift || verticalSpeed <= 0f))
                    {
                        jumpInFlight = false;
                        if (jumpHadLift) jumpLanding = JumpLandingDuration;
                    }
                }
                UpdateWalkingAnimation(displacement, running);
                if (footsteps) footsteps.Advance(displacement, input.sqrMagnitude > 0f, player.isGrounded, running, terrainStream);
                if (terrainStream && terrainStream.HasSource && player.transform.position.y < terrainStream.RecoveryHeight)
                {
                    terrainStream.RestoreSourceTile();
                    PlacePlayerAtSpawn();
                    jumpInFlight = false;
                    jumpLanding = 0f;
                    verticalSpeed = 0;
                }
            }
            if (driving && horn && mouse?.rightButton.isPressed == true) { if (!horn.isPlaying) horn.Play(); }
            else if (horn && horn.isPlaying) horn.Stop();
        }

        void OpenTerminal(Terminal terminal)
        {
            activeTerminal = terminal;
            terminalScreen ??= new TerminalScreen(transform, terminal, CloseTerminal);
            UnlockCursor();
            terminalScreen.Open(terminal.Title);
        }

        void CloseTerminal()
        {
            terminalScreen.Close();
            activeTerminal = null;
            LockCursor();
        }

        void PlacePlayerAtSpawn()
        {
            Vector3 spawn = terrainStream.SpawnPosition;
            if (OverlapsTruckAtSpawn(spawn))
            {
                for (int radius = 4; radius <= 24; radius += 4)
                {
                    for (int direction = 0; direction < 8; direction++)
                    {
                        float angle = direction * Mathf.PI / 4f;
                        Vector2 offset = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
                        Vector3 candidate = terrainStream.PlayerSpawnWithOffset(offset);
                        if (OverlapsTruckAtSpawn(candidate)) continue;
                        PlacePlayer(candidate);
                        return;
                    }
                }
            }
            PlacePlayer(spawn);
        }

        bool OverlapsTruckAtSpawn(Vector3 position)
        {
            foreach (var truck in workTrucks)
            {
                var box = truck.Box;
                if (!box || truck.WaitingForTerrain) continue;
                Vector3 local = box.transform.InverseTransformPoint(position) - box.center;
                if (Mathf.Abs(local.x) < box.size.x * .5f + player.radius
                    && Mathf.Abs(local.z) < box.size.z * .5f + player.radius) return true;
            }
            return false;
        }

        void PlacePlayer(Vector3 position)
        {
            player.enabled = false;
            player.transform.position = position;
            player.enabled = true;
        }

        Vector2 ReadMovement()
        {
            var k = Keyboard.current;
            if (k == null) return Vector2.zero;
            return Vector2.ClampMagnitude(new Vector2((k.dKey.isPressed ? 1 : 0) - (k.aKey.isPressed ? 1 : 0), (k.wKey.isPressed ? 1 : 0) - (k.sKey.isPressed ? 1 : 0)), 1);
        }

        void InitializeCarMotion()
        {
            if (!car.TryGetComponent(out carMotion))
                carMotion = car.gameObject.AddComponent<CarMotion>();
        }

        void FixedUpdate()
        {
            if (WaitingForTerrain) return;
            if (ModalOpen) return;
            Vector3 focus = driving ? car.position : player.transform.position;
            if (terrainStream && terrainStream.ShiftOriginIfNeeded(focus) && skidMarks != null)
                foreach (var mark in skidMarks) mark.Clear();
            if (!car || activeTruck.WaitingForTerrain || (!driving && terrainStream && terrainStream.HasSource
                && !terrainStream.HasTerrainAt(car.position))) return;

            float dt = Time.fixedDeltaTime;
            var keys = Keyboard.current;
            float throttle = driving && keys != null ? Axis(keys.wKey.isPressed, keys.sKey.isPressed) : 0f;
            float steer = driving && keys != null ? Axis(keys.dKey.isPressed, keys.aKey.isPressed) : 0f;
            bool handbrake = !driving || keys?.spaceKey.isPressed == true;
            if (!carMotion) InitializeCarMotion();
            steering = carMotion.StepSteering(steering, steer, dt);

            Vector3 forward = Vector3.ProjectOnPlane(car.rotation * Vector3.forward, Vector3.up).normalized;
            float oldSpeed = Vector3.Dot(carVelocity, forward);
            bool onRoute = carGrounded && terrainStream && terrainStream.IsOnLandRoute(car.position);
            float traction = onRoute ? 1f : carMotion.OffRouteTraction;
            bool boostHeld = driving && ShiftHeld;
            if (carGrounded)
                carVelocity = carMotion.Step(carVelocity, forward, throttle, boostHeld, handbrake, dt, traction);

            float longitudinalSpeed = Vector3.Dot(carVelocity, forward);
            bool underThrottle = driving && !handbrake && throttle != 0f;
            float acceleration = (longitudinalSpeed - oldSpeed) * Mathf.Sign(throttle) / dt;
            engineLoad = underThrottle ? Mathf.Lerp(.2f, 1f, Mathf.InverseLerp(0f, 8f, acceleration)) : 0f;
            boosting = underThrottle && boostHeld;
            onPavement = !terrainStream || !terrainStream.HasSource || onRoute;
            float requestedYawRate = carMotion.YawRate(steering, longitudinalSpeed, traction, handbrake);
            float yawRate = 0f;
            float heading = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg + requestedYawRate * dt;
            Quaternion flat = Quaternion.Euler(0f, heading, 0f);
            Vector3 position = car.position;
            Vector3 next = position + carVelocity * dt;

            // A supported truck carries the vertical speed it gained climbing the slope.
            // At a crest, the ground can fall away faster than gravity pulls the truck down.
            float gravity = Physics.gravity.y * carMotion.GravityMultiplier;
            float predictedHeight = position.y + (carVerticalSpeed + .5f * gravity * dt) * dt;
            Quaternion rotation = car.rotation;
            bool hasSupport = GroundPose(activeTruck, next, flat, 1f - Mathf.Exp(-10f * dt),
                out float supportHeight, out Quaternion supportRotation);
            if (hasSupport && carMotion.HasGroundContact(supportHeight, predictedHeight, carGrounded, carVelocity.magnitude))
            {
                next.y = supportHeight;
                yawRate = requestedYawRate;
                rotation = supportRotation;
                carVerticalSpeed = carGrounded ? (supportHeight - position.y) / dt : 0f;
                carGrounded = true;
            }
            else
            {
                next.y = predictedHeight;
                carVerticalSpeed += gravity * dt;
                carGrounded = false;
                if (hasSupport)
                {
                    float clearance = Mathf.Max(position.y, predictedHeight) - supportHeight;
                    yawRate = requestedYawRate * carMotion.NearGroundSteering(clearance);
                    rotation = Quaternion.AngleAxis(yawRate * dt, Vector3.up) * car.rotation;
                }
            }

            float rollingDistance = 0f;
            if (terrainStream && terrainStream.HasSource && activeTruck.Site.HasValue && next.y < terrainStream.RecoveryHeight)
            {
                var site = activeTruck.Site.Value;
                activeTruck.WaitingForTerrain = !terrainStream.GetVehicleSpawn(site, out next);
                rotation = Quaternion.Euler(0f, site.Heading, 0f);
                if (!activeTruck.WaitingForTerrain
                    && GroundPose(activeTruck, next, rotation, 1f, out float resetHeight, out Quaternion resetRotation))
                {
                    next.y = resetHeight;
                    rotation = resetRotation;
                }
                carVelocity = Vector3.zero;
                carVerticalSpeed = 0f;
                carGrounded = true;
            }
            else
            {
                ResolveTreeCollision(position, ref next, ref rotation);
                // Project resolved movement onto the truck heading so sideways slip does not drive wheel spin.
                rollingDistance = Vector3.Dot(next - position, forward);
            }

            foreach (var wheel in activeTruck.Wheels)
                wheel.UpdatePose(rollingDistance, steering);

            car.MoveRotation(rotation);
            car.MovePosition(next);
            UpdateSnowTireTracks(position, next, rotation);

            Vector3 headingForward = Vector3.ProjectOnPlane(rotation * Vector3.forward, Vector3.up).normalized;
            Vector3 headingRight = Vector3.Cross(Vector3.up, headingForward);
            float lateralSpeed = Vector3.Dot(carVelocity, headingRight);
            float slip = Mathf.Atan2(Mathf.Abs(lateralSpeed), Mathf.Abs(Vector3.Dot(carVelocity, headingForward)) + .1f);
            skidding = driving && carGrounded && carVelocity.sqrMagnitude > 25f
                && Mathf.Abs(lateralSpeed) > 1.25f && slip > 7f * Mathf.Deg2Rad;
            tyreSlip = skidding ? Mathf.InverseLerp(1.25f, 9f, Mathf.Abs(lateralSpeed)) : 0f;
            float pitchTarget = carGrounded ? Mathf.Clamp(-(longitudinalSpeed - oldSpeed) / dt * .35f, -4f, 4f) : 0f;
            float rollTarget = carGrounded ? Mathf.Clamp(yawRate * Mathf.Abs(longitudinalSpeed) * .009f, -6f, 6f) : 0f;
            bodyPitch = Mathf.Lerp(bodyPitch, pitchTarget, 1f - Mathf.Exp(-7f * dt));
            bodyRoll = Mathf.Lerp(bodyRoll, rollTarget, 1f - Mathf.Exp(-7f * dt));
            if (carBody) carBody.localRotation = Quaternion.Euler(bodyPitch, 0f, bodyRoll);
        }

        private void UpdateSnowTireTracks(Vector3 previous, Vector3 next, Quaternion rotation)
        {
            var weather = WeatherController.Instance;
            if (!driving || !carGrounded || !terrainStream || !weather || !weather.CanMarkSnow)
            {
                snowTrackTruck = null;
                return;
            }

            Vector2 mapPosition = terrainStream.ToMapPosition(next);
            Vector2 travel = mapPosition - lastSnowTrackPosition;
            if (snowTrackTruck != car || travel.sqrMagnitude > 9f)
            {
                travel = mapPosition - terrainStream.ToMapPosition(previous);
                lastSnowTrackPosition = mapPosition - travel;
                snowTrackTruck = car;
            }

            float distance = travel.magnitude;
            if (distance < .24f)
            {
                return;
            }

            lastSnowTrackPosition = mapPosition;
            Vector2 direction = travel / distance;
            foreach (Vector3 contact in activeTruck.TireContacts)
            {
                if (GroundAt(next + rotation * contact, out var hit))
                {
                    weather.MarkSnowTire(hit, direction, Mathf.Min(distance, 1.5f));
                }
            }
        }

        void ResolveTreeCollision(Vector3 position, ref Vector3 next, ref Quaternion rotation)
        {
            if (!carBox || !carBox.enabled || treeTrunkMask == 0) return;

            Vector3 scale = car.transform.lossyScale;
            Vector3 centerOffset = Vector3.Scale(carBox.center, scale);
            Vector3 halfSize = Vector3.Scale(carBox.size * .5f,
                new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            Quaternion startRotation = car.rotation;
            Vector3 displacement = next - position;
            float distance = displacement.magnitude;

            // The kinematic body needs a sweep because MovePosition follows the requested pose.
            if (distance > .0001f)
            {
                Vector3 direction = displacement / distance;
                if (Physics.BoxCast(position + startRotation * centerOffset, halfSize, direction,
                    out var hit, startRotation, distance + TreeContactGap, treeTrunkMask, QueryTriggerInteraction.Ignore))
                {
                    next = position + direction * Mathf.Clamp(hit.distance - TreeContactGap, 0f, distance);
                    Vector3 horizontalNormal = Vector3.ProjectOnPlane(hit.normal, Vector3.up).normalized;
                    if (carAudio)
                    {
                        Vector3 impactVelocity = carVelocity + Vector3.up * carVerticalSpeed;
                        carAudio.PlayImpact(-Vector3.Dot(impactVelocity, hit.normal));
                    }
                    float inwardSpeed = Vector3.Dot(carVelocity, horizontalNormal);
                    if (inwardSpeed < 0f) carVelocity -= horizontalNormal * inwardSpeed;
                    if (carGrounded)
                        carVerticalSpeed = (next.y - position.y) / Time.fixedDeltaTime;
                    else if (carVerticalSpeed * hit.normal.y < 0f)
                        carVerticalSpeed *= 1f - hit.normal.y * hit.normal.y;
                }
            }

            // A front or rear corner can reach a trunk as the truck turns at low speed.
            if (Quaternion.Angle(startRotation, rotation) > .01f &&
                Physics.CheckBox(next + rotation * centerOffset, halfSize, rotation,
                    treeTrunkMask, QueryTriggerInteraction.Ignore))
                rotation = startRotation;
        }

        static float Axis(bool positive, bool negative) => (positive ? 1f : 0f) - (negative ? 1f : 0f);

        bool GroundPose(WorkTruck truck, Vector3 next, Quaternion flat, float tiltBlend, out float height, out Quaternion rotation)
        {
            height = 0f;
            rotation = truck.Body.rotation;
            if (!GroundAt(next, out var center)) return false;

            Vector3 forward = flat * Vector3.forward;
            Vector3 right = flat * Vector3.right;
            Vector3 normal = center.normal;
            // The full footprint supports the chassis at hill crests and on uneven ground.
            if (GroundAt(next + forward * 2.2f, out var f) && GroundAt(next - forward * 2.2f, out var b)
                && GroundAt(next + right * .9f, out var r) && GroundAt(next - right * .9f, out var l))
                normal = Vector3.Cross(f.point - b.point, r.point - l.point).normalized;
            Vector3 up = Vector3.Slerp(truck.Body.rotation * Vector3.up, normal, tiltBlend);
            // Follow the slope without allowing pitch or roll to steer the truck.
            Vector3 slopeForward = Vector3.Cross(right, up);
            rotation = Quaternion.LookRotation(slopeForward, up);
            height = float.NegativeInfinity;
            foreach (Vector3 contact in truck.TireContacts)
            {
                Vector3 tread = rotation * contact;
                if (GroundAt(next + tread, out var support))
                    height = Mathf.Max(height, support.point.y - tread.y + TireGroundGap);
            }
            if (float.IsNegativeInfinity(height)) height = center.point.y + .75f;
            return true;
        }

        bool GroundAt(Vector3 point, out RaycastHit ground)
        {
            ground = default;
            float nearest = float.PositiveInfinity;
            int count = Physics.RaycastNonAlloc(point + Vector3.up * 20, Vector3.down, groundHits, 60, ~treeTrunkMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                var hit = groundHits[i];
                if (hit.distance >= nearest || hit.collider.transform.IsChildOf(player.transform)
                    || (hit.rigidbody && hit.rigidbody.TryGetComponent<CarMotion>(out _))) continue;
                nearest = hit.distance;
                ground = hit;
            }
            if (nearest == float.PositiveInfinity) return false;
            return true;
        }

        void LateUpdate()
        {
            ApplyJumpPose();
            UpdateTyreAudio();
            if (carAudio)
            {
                bool active = driving && !ModalOpen && !WaitingForTerrain;
                float speed = carVelocity.magnitude;
                float speedRatio = Mathf.InverseLerp(0f, carMotion.MaxForwardKmh / 3.6f, speed);
                carAudio.UpdateMix(active, !thirdPerson, speed, speedRatio, active ? engineLoad : 0f,
                    boosting, carGrounded, onPavement);
            }
            if (ModalOpen) return;

            if (driving && thirdPerson && Time.unscaledTime - lastDrivingLook > 1.25f)
            {
                float follow = 1f - Mathf.Exp(-3.5f * Time.deltaTime);
                yaw = Mathf.LerpAngle(yaw, car.transform.eulerAngles.y, follow);
                pitch = Mathf.Lerp(pitch, 12f, follow);
            }
            Quaternion look = Quaternion.Euler(pitch, yaw, 0);
            Vector3 anchor = player.transform.position + Vector3.up * .65f;
            if (driving)
            {
                anchor = seatedCharacter
                    ? seatedCharacter.transform.parent.TransformPoint(driverHeadPosition + new Vector3(0f, .08f, .12f))
                    : car.transform.TransformPoint(new Vector3(-.4f, 1.15f, .25f));
            }
            Vector3 position = anchor;
            if (thirdPerson)
            {
                Vector3 pivot = driving ? car.transform.position + Vector3.up * 1.9f : anchor + Vector3.up * .35f;
                float distance = driving
                    ? ClampCameraDistance(drivingCameraDistance, drivingCameraZoomRange)
                    : ClampCameraDistance(walkingCameraDistance, walkingCameraZoomRange);
                position = pivot - look * Vector3.forward * distance;
                // Ignore the controlled body, but pull the camera in before other obstacles.
                int count = Physics.SphereCastNonAlloc(pivot, .15f, (position - pivot).normalized, cameraHits, distance, ~0, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < count; i++)
                {
                    var hit = cameraHits[i];
                    if (hit.collider.transform.IsChildOf(player.transform) || hit.rigidbody == car)
                    {
                        continue;
                    }

                    distance = Mathf.Min(distance, Mathf.Max(.2f, hit.distance - .1f));
                }
                position = pivot - look * Vector3.forward * distance;
            }
            view.transform.SetPositionAndRotation(position, look);
            UpdateSkidMarks();
        }

        private static float ClampCameraDistance(float distance, Vector2 range)
        {
            float nearest = Mathf.Max(.2f, range.x);
            return Mathf.Clamp(distance, nearest, Mathf.Max(nearest, range.y));
        }

        bool NearCar() => FindNearbyTruck() != null;

        WorkTruck FindNearbyTruck()
        {
            WorkTruck nearest = null;
            float nearestDistanceSquared = 4f;
            Vector3 position = player.transform.position;
            foreach (var truck in workTrucks)
            {
                if (!truck.Box || truck.WaitingForTerrain) continue;
                float distanceSquared = (truck.Box.ClosestPoint(position) - position).sqrMagnitude;
                if (distanceSquared >= nearestDistanceSquared) continue;
                nearest = truck;
                nearestDistanceSquared = distanceSquared;
            }
            return nearest;
        }

        bool _bOriginalThirdPersonState = true;
        void Enter()
        {
            var truck = FindNearbyTruck();
            if (truck == null) return;
            SelectWorkTruck(truck);
            driving = true;
            engineLoad = 0f;
            boosting = false;
            player.enabled = false;
            if (footsteps) footsteps.Stop();
            EnsureDriver();
            yaw = car.rotation.eulerAngles.y;
            pitch = 12f;
            lastDrivingLook = Time.unscaledTime;
            _bOriginalThirdPersonState = thirdPerson;
            thirdPerson = true;
            UpdateVisibility();
        }

        void TryExit()
        {
            if (!carGrounded || carVelocity.sqrMagnitude > 4f) return;
            Vector3[] offsets = { Vector3.left * 1.8f, Vector3.right * 1.8f, Vector3.back * 3.3f, Vector3.forward * 3.3f };
            foreach (Vector3 offset in offsets)
            {
                Vector3 candidate = car.transform.TransformPoint(offset);
                if (!Physics.Raycast(candidate + Vector3.up * 4, Vector3.down, out var ground, 10, ~0, QueryTriggerInteraction.Ignore)) continue;
                candidate.y = ground.point.y + 1.05f;
                int count = Physics.OverlapCapsuleNonAlloc(candidate + Vector3.down * .55f, candidate + Vector3.up * .55f, .43f, exitHits, ~0, QueryTriggerInteraction.Ignore);
                bool blocked = false;
                for (int i = 0; i < count; i++)
                {
                    if (!exitHits[i].transform.IsChildOf(player.transform))
                    {
                        blocked = true;
                    }
                }

                if (blocked) continue;
                player.transform.position = candidate;
                player.enabled = true;
                verticalSpeed = 0;
                driving = false;
                carVerticalSpeed = 0f;
                steering = 0f;
                carVelocity = Vector3.zero;
                skidding = false;
                if (!car.isKinematic) car.linearVelocity = Vector3.zero;
                if (horn) horn.Stop();
                thirdPerson = _bOriginalThirdPersonState;
                UpdateVisibility();
                return;
            }
        }

        void InitializeWalkingCharacter()
        {
            if (!walkingCharacterPrefab || !walkingAnimatorController) return;

            GameObject visual = Instantiate(walkingCharacterPrefab, player.transform, false);
            visual.transform.localPosition = player.center - Vector3.up * (player.height * .5f);
            visual.transform.localRotation = Quaternion.identity;
            walkingAnimator = visual.GetComponent<Animator>();
            if (!walkingAnimator)
            {
                Debug.LogWarning("The walking prefab needs an Animator on its root.", visual);
                Destroy(visual);
                return;
            }

            foreach (var collider in visual.GetComponentsInChildren<Collider>(true))
                collider.enabled = false;
            walkingAnimator.runtimeAnimatorController = walkingAnimatorController;
            walkingAnimator.applyRootMotion = false;
            if (walkingAnimator.isHuman)
            {
                jumpHips = walkingAnimator.GetBoneTransform(HumanBodyBones.Hips);
                for (int i = 0; i < JumpJoints.Length; i++)
                    jumpBones[i] = walkingAnimator.GetBoneTransform(JumpJoints[i]);
            }
            thirdPerson = true;
        }

        void UpdateWalkingAnimation(Vector3 displacement, bool running)
        {
            if (!walkingAnimator || !walkingAnimator.isActiveAndEnabled) return;
            displacement.y = 0f;
            float movementThreshold = .15f * Time.deltaTime;
            bool moving = displacement.sqrMagnitude > Mathf.Max(.000001f, movementThreshold * movementThreshold);

            int state = moving && (!jumpInFlight || movingJump) ? (running ? RunState : WalkState) : IdleState;
            if (walkingState == state) return;
            walkingAnimator.CrossFadeInFixedTime(state, .12f, 0);
            walkingState = state;
        }

        void RestoreJumpPose()
        {
            if (!jumpPoseApplied) return;

            for (int i = 0; i < jumpBones.Length; i++)
                if (jumpBones[i]) jumpBones[i].localRotation = jumpBaseRotations[i];
            jumpHips.localPosition = jumpBaseHipPosition;
            jumpPoseApplied = false;
        }

        void ApplyJumpPose()
        {
            if (!jumpHips || driving || ModalOpen || !walkingAnimator.isActiveAndEnabled
                || (!jumpInFlight && jumpLanding <= 0f)) return;

            // Apply the pose after locomotion evaluation and restore it before the next frame.
            for (int i = 0; i < jumpBones.Length; i++)
                if (jumpBones[i]) jumpBaseRotations[i] = jumpBones[i].localRotation;
            jumpBaseHipPosition = jumpHips.localPosition;
            jumpPoseApplied = true;

            float launch = jumpInFlight ? Mathf.SmoothStep(0f, 1f, jumpElapsed / .08f) : 0f;
            float rise = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-4f, 4f, verticalSpeed));
            float push = launch * (1f - Mathf.SmoothStep(0f, 1f, jumpElapsed / .2f));
            float reach = launch * rise;
            float touchdown = 1f - jumpLanding / JumpLandingDuration;
            float impact = jumpLanding > 0f
                ? Mathf.SmoothStep(0f, 1f, touchdown / .22f)
                    * (1f - Mathf.SmoothStep(0f, 1f, (touchdown - .22f) / .78f))
                : 0f;
            Vector3 right = walkingAnimator.transform.right;

            int lead = leftJumpLead ? 0 : 1;
            int trail = 1 - lead;
            Transform root = walkingAnimator.transform;
            float airborneWeight = launch * Mathf.SmoothStep(.25f, 1f, Mathf.InverseLerp(-7f, -2f, verticalSpeed));
            Bend(0, right, 20f * push + 9f * reach + 16f * impact);
            Bend(1 + lead, right, 22f * push + 17f * reach);
            Bend(1 + trail, right, -38f * push - 30f * reach);
            Bend(3 + trail, right, -24f * reach);

            // Aim the legs at a jump pose so the running stride cannot cancel the knee lift.
            AimJumpBone(5 + lead, 7 + lead, root.TransformDirection(new Vector3(0f, -1f, .35f + rise)), airborneWeight);
            AimJumpBone(5 + trail, 7 + trail, root.TransformDirection(new Vector3(0f, -1f, -.45f)), airborneWeight);
            AimJumpBone(7 + lead, 9 + lead, root.TransformDirection(new Vector3(0f, -1f, -.65f * rise)), airborneWeight);
            AimJumpBone(7 + trail, 9 + trail, root.TransformDirection(new Vector3(0f, -1f, -1.45f * rise)), airborneWeight);
            Bend(5 + lead, right, -15f * impact);
            Bend(5 + trail, right, -15f * impact);
            Bend(7 + lead, right, 29f * impact);
            Bend(7 + trail, right, 29f * impact);
            jumpHips.position -= walkingAnimator.transform.up * (.10f * impact);
        }

        void AimJumpBone(int joint, int child, Vector3 direction, float weight)
        {
            Transform bone = jumpBones[joint];
            Transform end = jumpBones[child];
            if (!bone || !end || weight <= 0f) return;

            Quaternion turn = Quaternion.FromToRotation(end.position - bone.position, direction);
            bone.rotation = Quaternion.Slerp(Quaternion.identity, turn, weight) * bone.rotation;
        }

        void Bend(int joint, Vector3 axis, float degrees)
        {
            Transform bone = jumpBones[joint];
            if (bone) bone.rotation = Quaternion.AngleAxis(degrees, axis) * bone.rotation;
        }

        void UpdateVisibility()
        {
            bool showWalkingVisual = !driving && thirdPerson;
            playerVisual.enabled = showWalkingVisual && !walkingAnimator;
            if (walkingAnimator && walkingAnimator.gameObject.activeSelf != showWalkingVisual)
            {
                walkingAnimator.gameObject.SetActive(showWalkingVisual);
                walkingState = 0;
            }
            if (driving)
            {
                jumpInFlight = false;
                jumpLanding = 0f;
            }
            if (seatedCharacter)
            {
                seatedCharacter.SetActive(driving);
                foreach (var renderer in seatedHeadRenderers)
                    renderer.forceRenderingOff = !thirdPerson;
            }
            if (seatedDriver) seatedDriver.enabled = driving && thirdPerson;
            if (seatedTorso) seatedTorso.enabled = driving && !thirdPerson;
        }

        void EnsureDriver()
        {
            if (seatedCharacter || seatedDriver) return;
            if (walkingCharacterPrefab && seatedDriverPose && TryCreateSeatedCharacter()) return;

            seatedDriver = DriverMesh("Seated Driver Capsule", new Vector3(-.4f, .65f, .15f), new Vector3(.7f, .65f, .7f));
            seatedTorso = DriverMesh("First Person Torso", new Vector3(-.4f, .45f, .15f), new Vector3(.7f, .3f, .7f));
        }

        bool TryCreateSeatedCharacter()
        {
            // Mount to the chassis visual so the driver follows its pitch and roll.
            Transform mount = carBody ? carBody : car.transform.Find("Rectangle Body");
            if (!mount) mount = car.transform;
            var character = Instantiate(walkingCharacterPrefab, mount, false);
            character.name = "Seated Bubba";
            character.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);

            var animator = character.GetComponent<Animator>();
            Transform head = animator && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Head) : null;
            if (!head)
            {
                character.SetActive(false);
                Destroy(character);
                return false;
            }

            foreach (var collider in character.GetComponentsInChildren<Collider>(true))
                collider.enabled = false;

            // The preview clip keys the skeleton directly. Sample and hold its final frame.
            animator.enabled = false;
            animator.runtimeAnimatorController = null;
            animator.avatar = null;
            seatedDriverPose.SampleAnimation(character, seatedDriverPose.length);
            character.transform.localPosition += driverHeadPosition - mount.InverseTransformPoint(head.position);

            var headRenderers = new System.Collections.Generic.List<Renderer>();
            foreach (var renderer in character.GetComponentsInChildren<Renderer>(true))
            {
                string meshName = renderer.gameObject.name;
                if (meshName.StartsWith("Head1_", System.StringComparison.Ordinal)
                    || meshName.StartsWith("haircut_", System.StringComparison.Ordinal)
                    || meshName.StartsWith("helmet_", System.StringComparison.Ordinal)
                    || meshName.StartsWith("cap_", System.StringComparison.Ordinal))
                    headRenderers.Add(renderer);
            }
            seatedHeadRenderers = headRenderers.ToArray();
            seatedCharacter = character;
            return true;
        }

        Renderer DriverMesh(string name, Vector3 position, Vector3 scale)
        {
            var visual = new GameObject(name);
            visual.transform.SetParent(car.transform, false);
            visual.transform.localPosition = position;
            visual.transform.localScale = scale;
            visual.AddComponent<MeshFilter>().sharedMesh = playerVisual.GetComponent<MeshFilter>().sharedMesh;
            var renderer = visual.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = playerVisual.sharedMaterial;
            return renderer;
        }

        void UpdateTyreAudio()
        {
            if (!tyreSkid) return;
            float target = driving && !ModalOpen ? tyreSlip * .5f : 0f;
            tyreSkid.volume = Mathf.MoveTowards(tyreSkid.volume, target, Time.unscaledDeltaTime * 3f);
            if (tyreSkid.volume > 0f && !tyreSkid.isPlaying) tyreSkid.Play();
            else if (tyreSkid.volume == 0f && tyreSkid.isPlaying) tyreSkid.Stop();
        }

        static AudioClip CreateTyreSkidClip()
        {
            const int sampleRate = 22050;
            var samples = new float[sampleRate];
            var random = new System.Random(81);
            float fast = 0f, slow = 0f;
            for (int i = 0; i < samples.Length; i++)
            {
                float noise = (float)random.NextDouble() * 2f - 1f;
                fast += (noise - fast) * .35f;
                slow += (noise - slow) * .045f;
                float edge = Mathf.Clamp01(Mathf.Min(i, samples.Length - 1 - i) / 80f);
                samples[i] = (fast - slow) * edge * .75f;
            }

            var clip = AudioClip.Create("Generated tyre scrub", samples.Length, 1, sampleRate, false);
            clip.SetData(samples, 0);
            return clip;
        }

        void UpdateSkidMarks()
        {
            if (skidMarks == null)
            {
                if (!skidding) return;
                skidMarks = new TrailRenderer[2];
                skidMaterial = new Material(playerVisual.sharedMaterial);
                skidMaterial.color = new Color(.12f, .12f, .12f);
                for (int i = 0; i < 2; i++)
                {
                    var mark = new GameObject("Tyre Skid " + i).AddComponent<TrailRenderer>();
                    mark.transform.SetParent(transform, false);
                    mark.time = 15; mark.startWidth = mark.endWidth = .16f;
                    mark.minVertexDistance = .12f; mark.sharedMaterial = skidMaterial;
                    mark.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    mark.emitting = false; skidMarks[i] = mark;
                }
            }
            for (int i = 0; i < skidMarks.Length; i++)
            {
                Vector3 point = car.transform.TransformPoint(new Vector3(i == 0 ? -.8f : .8f, 0, -1.65f));
                bool contact = GroundAt(point, out var hit);
                if (contact)
                {
                    float routeLift = terrainStream && hit.collider is TerrainCollider
                        ? terrainStream.LandRouteHeightOffset(hit.point)
                        : 0f;
                    skidMarks[i].transform.position = hit.point + Vector3.up * routeLift + hit.normal * .025f;
                }
                skidMarks[i].emitting = skidding && contact;
            }
        }

        void OnDisable()
        {
            if (fieldPager?.IsOpen == true)
            {
                fieldPager.Close();
                LockCursor();
            }
            if (terminalScreen?.IsOpen == true) CloseTerminal();
            if (fieldReceiver?.IsOpen != true) return;
            fieldReceiver.Close();
            LockCursor();
        }

        void OpenPauseMenu()
        {
            runtimeSettings ??= new RuntimeSettingsPanel(transform, CloseRuntimeSettings, ReturnToMainMenu, QuitGame);
            timeScaleBeforePause = Time.timeScale;
            Time.timeScale = 0f;
            runtimeSettings.Open();
            if (horn && horn.isPlaying) horn.Stop();
            if (footsteps) footsteps.Stop();
            UnlockCursor();
        }

        void CloseRuntimeSettings()
        {
            if (runtimeSettings?.IsOpen != true) return;
            runtimeSettings.Close();
            Time.timeScale = timeScaleBeforePause;
            LockCursor();
        }

        void ReturnToMainMenu()
        {
            CloseRuntimeSettings();
            UnityEngine.SceneManagement.SceneManager.LoadScene("MainMenu");
        }

        void QuitGame()
        {
            CloseRuntimeSettings();
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        void OnDestroy()
        {
            if (runtimeSettings?.IsOpen == true) Time.timeScale = timeScaleBeforePause;
            runtimeSettings?.Dispose();
            fieldReceiver?.Dispose();
            terminalScreen?.Dispose();
            if (walkingAnimator) Destroy(walkingAnimator.gameObject);
            foreach (var truck in workTrucks)
                if (truck.Body) Destroy(truck.Body.gameObject);
            if (skidMaterial) Destroy(skidMaterial);
            if (tyreSkid) Destroy(tyreSkid);
            if (generatedTyreSkid) Destroy(generatedTyreSkid);
        }

        private void PlaceMapBatteries()
        {
            for (int index = pendingBatteries.Count - 1; index >= 0; index--)
            {
                var point = pendingBatteries[index];
                if (!terrainStream.GetEntitySpawn(point, .14f, out Vector3 position))
                {
                    continue;
                }

                BatteryItemEntity battery = Instantiate(batteryPrefab, position, Quaternion.Euler(0f, point.Heading, 0f));
                battery.ApplyPlacement(point);
                pendingBatteries.RemoveAt(index);
            }
        }

        private void PickUpNearbyItem()
        {
            float nearestSquared = 2.75f * 2.75f;
            ItemEntity nearest = null;
            foreach (ItemEntity item in FindObjectsByType<ItemEntity>(FindObjectsSortMode.None))
            {
                float distanceSquared = (item.transform.position - inventoryOwner.WorldPosition).sqrMagnitude;
                if (item.isActiveAndEnabled && item.CanCarry && !item.Owner && item.Definition && distanceSquared < nearestSquared)
                {
                    nearest = item;
                    nearestSquared = distanceSquared;
                }
            }

            if (nearest)
            {
                inventoryOwner.TryPickUp(nearest);
            }
        }

        private bool DropInventoryItem(int slot)
        {
            if (!inventoryOwner || driving)
            {
                return false;
            }

            Vector3 target = player.transform.position + player.transform.forward * 1.35f;
            if (!GroundAt(target, out RaycastHit hit))
            {
                return false;
            }

            return inventoryOwner.TryDrop(slot, hit.point + Vector3.up * .14f, player.transform.rotation);
        }

        private void CloseInventory()
        {
            if (inventoryPanel.IsOpen)
            {
                inventoryPanel.Toggle();
                LockCursor();
            }
        }

        void OnGUI()
        {
            if (WaitingForTerrain) return;

            if (inventoryPanel.IsOpen && inventoryOwner)
            {
                inventoryPanel.Draw(inventoryOwner, DropInventoryItem, CloseInventory);
                return;
            }

            if (fieldPager?.IsOpen == true)
            {
                fieldPager.Draw();
                return;
            }

            if (worldMap && worldMap.IsOpen)
            {
                if (Event.current.type == EventType.Repaint)
                {
                    worldMap.Draw(driving ? car.position : player.transform.position,
                        driving ? car.rotation.eulerAngles.y : player.transform.eulerAngles.y, missionManager);
                }

                return;
            }

            if (ModalOpen)
            {
                return;
            }

            missionManager?.DrawHud();
            if (driving)
            {
                GUI.Box(new Rect(Screen.width - 216, 16, 200, 30), $"{carVelocity.magnitude * 3.6f:0} km/h" + (skidding ? "   SKIDDING" : ""));
            }
            
            Vector3 position = driving ? car.transform.position : player.transform.position;

            if (Event.current.type == EventType.Repaint)
            {
                if (minimap)
                {
                    float heading = view ? view.transform.eulerAngles.y
                        : (driving ? car.rotation.eulerAngles.y : player.transform.eulerAngles.y);
                    minimap.Draw(position, heading, missionManager);
                }
                if (!driving)
                {
                    const float radius = 2.5f;
                    var dot = new Rect(Screen.width * .5f - radius, Screen.height * .5f - radius,
                        radius * 2, radius * 2);
                    GUI.DrawTexture(dot, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, Color.white, 0f, radius);
                }
            }

            if (terrainStream && terrainStream.GetTile(position) is Vector2Int tile)
            {
                GUI.Box(new Rect(Screen.width - 216, driving ? 54 : 16, 200, 30), $"Tile ({tile.x}, {tile.y})");
            }

            if (!driving && Terminal.FindNearby(position))
            {
                GUI.Box(new Rect(Screen.width / 2 - 105, Screen.height / 2 + 40, 210, 32), "Press E to Interact");
            }
            else if (!driving && NearCar())
            {
                GUI.Box(new Rect(Screen.width / 2 - 90, Screen.height / 2 + 40, 180, 32), "Press E to enter car");
            }

            DrawGameplayHelp();
        }

        private void DrawGameplayHelp()
        {
            if (Keyboard.current?.periodKey.isPressed != true)
            {
                return;
            }

            float width = Mathf.Min(690f, Screen.width - 32f);
            var bounds = new Rect((Screen.width - width) * .5f, (Screen.height - 112f) * .5f, width, 112f);
            var style = new GUIStyle(GUI.skin.box) { wordWrap = true };
            GUI.Box(bounds, driving
                ? "HELP  ·  DRIVING   |   W accelerate   ·   S brake/reverse   ·   A/D steer   ·   Shift boost   ·   Space handbrake\nMouse look   ·   RMB horn   ·   E leave   ·   ` camera   ·   Esc pause\nI receiver   ·   P pager   ·   M map   ·   B inventory   ·   = / - minimap"
                : "HELP  ·  WALKING   |   WASD move   ·   Shift sprint   ·   Mouse look   ·   Space jump\nE enter nearby car   ·   ` switch camera   ·   Esc pause\nI receiver   ·   P pager   ·   M map   ·   B inventory   ·   F pick up   ·   = / - minimap", style);
        }

        bool WaitingForTerrain => terrainStream != null && terrainStream.HasSource && !terrainStream.InitialWindowReady;
        bool ModalOpen => runtimeSettings?.IsOpen == true || OtherModalOpen;
        bool OtherModalOpen => inventoryPanel.IsOpen || fieldPager?.IsOpen == true || (worldMap && worldMap.IsOpen) || fieldReceiver?.IsOpen == true || terminalScreen?.IsOpen == true;
    }
}
