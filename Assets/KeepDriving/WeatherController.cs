using UnityEngine;
using UnityEngine.Audio;

namespace KeepDriving
{
    /// <summary>
    /// Blends sky, fog, wind, and camera-local rain from a single weather preset.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class WeatherController : MonoBehaviour
    {
        public enum WeatherPreset
        {
            Clear,
            Overcast,
            Rain
        }

        public static WeatherController Instance { get; private set; }
        internal float FoliageWind { get; private set; }

        [SerializeField] private WeatherPreset preset = WeatherPreset.Rain;
        [SerializeField, Range(0f, 1f), Tooltip("Controls rainfall during the Rain preset. 1 is a torrential downpour.")]
        private float rainIntensity = .9f;
        [SerializeField, Range(0f, 1f), Tooltip("Controls snowfall independently of the weather preset and rain.")]
        private float snowIntensity;
        [SerializeField, Range(0f, 1f)] private float maximumSnowCoverage = .9f;
        [SerializeField, Min(1f)] private float snowAccumulationSeconds = 60f;
        [SerializeField, Min(1f)] private float snowMeltSeconds = 150f;
        internal bool CanMarkSnow => snowCoverage >= .12f && terrainStream && terrainStream.HasSource;
        [SerializeField, Min(1f)] private float puddleFillSeconds = 60f;
        [SerializeField, Min(1f)] private float puddleDrainSeconds = 100f;
        [SerializeField, Min(0f)] private float transitionSeconds = 40f;
        [SerializeField, Range(0f, 360f)] private float windHeading = 65f;
        [SerializeField, Min(0f)] private float gustStrength = 3f;
        [SerializeField, Range(0f, 1f)] private float audioVolume = .45f;
        [SerializeField] private Camera view;
        [SerializeField] private PrototypeController driver;
        [SerializeField] private TerrainStream terrainStream;
        [SerializeField] private Light sun;
        [SerializeField] private Shader skyShader;
        [SerializeField] private Shader rainShader;
        [SerializeField] private AudioMixerGroup audioOutput;
        [SerializeField] private AudioClip softRainClip;
        [SerializeField] private AudioClip mediumRainClip;
        [SerializeField] private AudioClip hardRainClip;
        [SerializeField] private LayerMask shelterLayers = Physics.DefaultRaycastLayers;

        private static readonly int CloudCover = Shader.PropertyToID("_CloudCover");
        private static readonly int CloudOffset = Shader.PropertyToID("_CloudOffset");
        private static readonly int HorizonColor = Shader.PropertyToID("_HorizonColor");
        private static readonly int RoadWetness = Shader.PropertyToID("_LostSignalRoadWetness");
        private static readonly int SnowCoverage = Shader.PropertyToID("_LostSignalSnowCoverage");
        private static readonly int RoadPuddles = Shader.PropertyToID("_LostSignalRoadPuddles");
        private static readonly int SplashMode = Shader.PropertyToID("_SplashMode");
        private static readonly int TreeWind = Shader.PropertyToID("_CTI_SRP_Wind");
        private static readonly int TreeTurbulence = Shader.PropertyToID("_CTI_SRP_Turbulence");

        private Material originalSky, sky, rainMaterial, splashMaterial;
        private readonly System.Random splashRandom = new();
        private Color originalFog;
        private float originalSunIntensity;
        private Vector4 originalTreeWind;
        private float originalTreeTurbulence, originalRoadWetness, originalRoadPuddles;
        private ParticleSystem rain, snow, splashes;
        private static readonly float[] RainAudioLevels = { .2f, .5f, 1f };
        private readonly AudioSource[] rainLayers = new AudioSource[RainAudioLevels.Length];
        private readonly AudioLowPassFilter[] rainFilters = new AudioLowPassFilter[RainAudioLevels.Length];
        private AudioClip generatedRainClip;
        private AudioSource windAudio;
        private float cloudCover, precipitationBlend, windSpeed, nextShelterCheck, nextGrassUpdate;
        private float ActiveRainIntensity => precipitationBlend * Mathf.Clamp01(rainIntensity);
        private float wetness, puddleLevel, splashTimer;
        private float snowCoverage, snowBurial, originalSnowCoverage;
        private SnowTracks snowTracks;
        private Vector2 cloudOffset;
        private Vector3 lastCameraPosition;
        private bool started, sheltered;

        public void SetPreset(WeatherPreset value)
        {
            preset = value;
        }

        private void OnEnable()
        {
            if (Instance && Instance != this)
            {
                enabled = false;
                return;
            }

            Instance = this;
        }

        private void LateUpdate()
        {
            if (!view)
            {
                view = Camera.main;
            }

            if (!view || (terrainStream && terrainStream.HasSource && !terrainStream.InitialWindowReady))
            {
                return;
            }

            (float clouds, float precipitation, float wind) = preset switch
            {
                WeatherPreset.Rain => (.94f, 1f, 8f),
                WeatherPreset.Overcast => (.72f, 0f, 5f),
                _ => (.24f, 0f, 1.5f)
            };
            if (!started)
            {
                StartWeather();
                cloudCover = clouds;
                precipitationBlend = precipitation;
                windSpeed = wind;
                wetness = ActiveRainIntensity;
            }

            float dt = Time.deltaTime;
            float blend = transitionSeconds > 0f ? dt / transitionSeconds : 1f;
            cloudCover = Mathf.MoveTowards(cloudCover, clouds, blend);
            precipitationBlend = Mathf.MoveTowards(precipitationBlend, precipitation, blend);
            windSpeed = Mathf.MoveTowards(windSpeed, wind, blend * 8f);
            float gust = Mathf.PerlinNoise(Time.time * .23f, 4f) * gustStrength * cloudCover;
            float gustPulse = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.36f, .68f,
                Mathf.PerlinNoise(Time.time * .4f, 12f)));
            Vector3 direction = Quaternion.Euler(0f, windHeading, 0f) * Vector3.forward;
            Vector3 windVelocity = direction * (windSpeed + gust);

            ApplySky(windVelocity, dt);
            FoliageWind = Mathf.Clamp01(windVelocity.magnitude / 12f);
            Shader.SetGlobalVector(TreeWind, new Vector4(direction.x, 0f, direction.z, FoliageWind));
            if (terrainStream && Time.time >= nextGrassUpdate)
            {
                terrainStream.ApplyGrassWind(FoliageWind);
                nextGrassUpdate = Time.time + .5f;
            }

            Shader.SetGlobalFloat(TreeTurbulence, gust * .15f);
            wetness = Mathf.MoveTowards(wetness, ActiveRainIntensity, dt * .10f);
            Shader.SetGlobalFloat(RoadWetness, wetness);
            UpdateRoadPuddles(dt);
            UpdateSnowCover(dt);
            // Steady wind tips falling drops slightly. Gusts carry them further sideways.
            UpdatePrecipitation(direction * (windSpeed * .19f + gustPulse * (gustStrength + gust) * .6f), windVelocity, dt);
        }

        private void UpdateSnowCover(float dt)
        {
            float snowfall = Mathf.Clamp01(snowIntensity);
            float limit = Mathf.Clamp01(maximumSnowCoverage);
            snowCoverage = Mathf.Min(snowCoverage, limit);
            if (snowfall > 0f)
            {
                snowCoverage = Mathf.MoveTowards(snowCoverage, limit,
                    snowfall * limit * dt / Mathf.Max(1f, snowAccumulationSeconds));
                snowBurial += snowfall * dt / 14f;
            }
            else
            {
                snowCoverage = Mathf.MoveTowards(snowCoverage, 0f, limit * dt / Mathf.Max(1f, snowMeltSeconds));
            }

            Shader.SetGlobalFloat(SnowCoverage, snowCoverage);
            if (snowTracks != null)
            {
                if (snowCoverage <= 0f || !terrainStream)
                {
                    ClearSnowTracks();
                }
                else
                {
                    Vector3 position = view.transform.position;
                    snowTracks.Update(position, terrainStream.ToMapPosition(position), snowBurial);
                }
            }
        }

        internal void MarkSnowFootstep(Vector3 foot, Vector3 forward)
        {
            if (!CanMarkSnow || !Physics.Raycast(foot + Vector3.up * .25f, Vector3.down, out RaycastHit hit,
                .65f, shelterLayers, QueryTriggerInteraction.Ignore) || hit.collider is not TerrainCollider)
            {
                return;
            }

            AddSnowMark(hit, new Vector2(forward.x, forward.z).normalized, .31f, .155f, true);
        }

        internal void MarkSnowTire(RaycastHit hit, Vector2 direction, float travel)
        {
            AddSnowMark(hit, direction, .32f + travel, .24f, false, travel * .5f);
        }

        private void AddSnowMark(RaycastHit hit, Vector2 direction, float length, float width,
            bool foot, float setback = 0f)
        {
            if (!CanMarkSnow || hit.collider is not TerrainCollider || hit.normal.y < .72f)
            {
                return;
            }

            snowTracks ??= new SnowTracks();
            Vector2 center = terrainStream.ToMapPosition(hit.point) - direction * setback;
            snowTracks.Add(center, direction, length, width, snowBurial, foot);
        }

        private void ClearSnowTracks()
        {
            snowTracks?.Dispose();
            snowTracks = null;
        }

        private void UpdateRoadPuddles(float dt)
        {
            float rainfall = ActiveRainIntensity;
            if (rainfall > .001f)
            {
                puddleLevel = Mathf.Clamp01(puddleLevel + rainfall * dt / Mathf.Max(1f, puddleFillSeconds));
            }
            else
            {
                puddleLevel = Mathf.MoveTowards(puddleLevel, 0f, dt / Mathf.Max(1f, puddleDrainSeconds));
            }

            Shader.SetGlobalFloat(RoadPuddles, puddleLevel);
        }

        private void StartWeather()
        {
            originalSky = RenderSettings.skybox;
            originalFog = RenderSettings.fogColor;
            originalSunIntensity = sun ? sun.intensity : 0f;
            originalTreeWind = Shader.GetGlobalVector(TreeWind);
            originalTreeTurbulence = Shader.GetGlobalFloat(TreeTurbulence);
            originalRoadWetness = Shader.GetGlobalFloat(RoadWetness);
            originalSnowCoverage = Shader.GetGlobalFloat(SnowCoverage);
            snowCoverage = 0f;
            snowBurial = 0f;
            originalRoadPuddles = Shader.GetGlobalFloat(RoadPuddles);
            puddleLevel = 0f;
            splashTimer = 0f;
            nextShelterCheck = 0f;
            nextGrassUpdate = 0f;
            lastCameraPosition = view.transform.position;

            if (skyShader)
            {
                sky = new Material(skyShader);
                RenderSettings.skybox = sky;
            }

            if (rainShader)
            {
                CreateRain();
                CreateSplashes();
            }

            if (softRainClip || mediumRainClip || hardRainClip)
            {
                CreateRainLayer(0, "Soft rain", softRainClip);
                CreateRainLayer(1, "Medium rain", mediumRainClip);
                CreateRainLayer(2, "Hard rain", hardRainClip);
            }
            else
            {
                generatedRainClip = GenerateAmbience("Rain ambience", true);
                CreateRainLayer(1, "Rain ambience", generatedRainClip);
            }

            windAudio = CreateAmbienceSource("Wind ambience", GenerateAmbience("Wind ambience", false));
            started = true;
        }

        private void ApplySky(Vector3 wind, float dt)
        {
            float overcast = Mathf.InverseLerp(.24f, .94f, cloudCover);
            Color fog = Color.Lerp(originalFog, new Color(.36f, .43f, .49f), overcast);
            RenderSettings.fogColor = fog;
            if (sun)
            {
                sun.intensity = originalSunIntensity * Mathf.Lerp(1f, .44f, overcast);
            }

            if (sky)
            {
                cloudOffset += new Vector2(wind.x, wind.z) * (dt * .0015f);
                sky.SetFloat(CloudCover, cloudCover);
                sky.SetVector(CloudOffset, new Vector4(cloudOffset.x, cloudOffset.y, 0f, 0f));
                sky.SetColor(HorizonColor, fog);
            }
        }

        private void CreateRain()
        {
            var emitter = new GameObject("Weather rain");
            emitter.transform.SetParent(transform, false);
            rain = emitter.AddComponent<ParticleSystem>();
            rain.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = rain.main;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startLifetime = new ParticleSystem.MinMaxCurve(.60f, .95f);
            main.startSpeed = 0f;
            main.startSize = new ParticleSystem.MinMaxCurve(.009f, .019f);
            main.maxParticles = 5200;
            main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;

            var shape = rain.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(23f, .15f, 23f);

            var velocity = rain.velocityOverLifetime;
            velocity.enabled = true;
            velocity.space = ParticleSystemSimulationSpace.World;
            velocity.x = new ParticleSystem.MinMaxCurve(-.45f, .45f);
            velocity.y = new ParticleSystem.MinMaxCurve(-19f, -14f);
            velocity.z = new ParticleSystem.MinMaxCurve(-.45f, .45f);

            var renderer = emitter.GetComponent<ParticleSystemRenderer>();
            renderer.renderMode = ParticleSystemRenderMode.Stretch;
            renderer.cameraVelocityScale = 0f;
            renderer.velocityScale = .014f;
            renderer.lengthScale = 1.6f;
            rainMaterial = new Material(rainShader);
            renderer.sharedMaterial = rainMaterial;
        }

        private void CreateSnow()
        {
            var emitter = new GameObject("Weather snow");
            emitter.transform.SetParent(transform, false);
            snow = emitter.AddComponent<ParticleSystem>();
            snow.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = snow.main;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startLifetime = new ParticleSystem.MinMaxCurve(3f, 5f);
            main.startSpeed = 0f;
            main.startSize = new ParticleSystem.MinMaxCurve(.035f, .105f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(.83f, .9f, .96f, .48f), new Color(1f, 1f, 1f, .92f));
            main.maxParticles = 3600;
            main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;

            var shape = snow.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(24f, 3f, 24f);

            var velocity = snow.velocityOverLifetime;
            velocity.enabled = true;
            velocity.space = ParticleSystemSimulationSpace.World;
            velocity.y = new ParticleSystem.MinMaxCurve(-2.3f, -1.1f);

            var flutter = snow.noise;
            flutter.enabled = true;
            flutter.strength = .6f;
            flutter.frequency = .55f;
            flutter.scrollSpeed = .45f;

            var renderer = emitter.GetComponent<ParticleSystemRenderer>();
            renderer.renderMode = ParticleSystemRenderMode.Billboard;
            renderer.sharedMaterial = rainMaterial;
        }

        private void UpdateSnow(Vector3 cameraPosition, Vector3 wind, bool underCover, bool cameraMoved)
        {
            float intensity = Mathf.Clamp01(snowIntensity);
            if (!snow)
            {
                if (underCover || intensity <= 0f || !rainMaterial)
                {
                    return;
                }

                CreateSnow();
            }

            if (underCover)
            {
                if (snow.isPlaying || snow.particleCount > 0)
                {
                    snow.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                }

                return;
            }

            if (cameraMoved)
            {
                snow.Clear(false);
            }

            Vector3 drift = wind * .22f;
            snow.transform.position = cameraPosition + Vector3.up * 4.5f - drift * 2.5f;
            var velocity = snow.velocityOverLifetime;
            velocity.x = new ParticleSystem.MinMaxCurve(drift.x - .5f, drift.x + .5f);
            velocity.z = new ParticleSystem.MinMaxCurve(drift.z - .5f, drift.z + .5f);
            var emission = snow.emission;
            emission.rateOverTime = intensity * Mathf.Lerp(85f, 880f, intensity);

            if (intensity > 0f && !snow.isPlaying)
            {
                snow.Play(false);
            }
            else if (intensity <= 0f && snow.isPlaying)
            {
                snow.Stop(false, ParticleSystemStopBehavior.StopEmitting);
            }
        }

        private void CreateSplashes()
        {
            var emitter = new GameObject("Rain splashes");
            emitter.transform.SetParent(transform, false);
            splashes = emitter.AddComponent<ParticleSystem>();
            splashes.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = splashes.main;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startSpeed = 0f;
            main.startLifetime = new ParticleSystem.MinMaxCurve(.14f, .26f);
            main.maxParticles = 32;

            var emission = splashes.emission;
            emission.enabled = false;
            var shape = splashes.shape;
            shape.enabled = false;
            var size = splashes.sizeOverLifetime;
            size.enabled = true;
            size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, .25f, 1f, 1f));
            var color = splashes.colorOverLifetime;
            color.enabled = true;
            var fade = new Gradient();
            fade.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0f, 1f) });
            color.color = fade;

            splashMaterial = new Material(rainShader);
            splashMaterial.SetFloat(SplashMode, 1f);
            var renderer = emitter.GetComponent<ParticleSystemRenderer>();
            renderer.renderMode = ParticleSystemRenderMode.HorizontalBillboard;
            renderer.sharedMaterial = splashMaterial;
            splashes.Play(false);
        }

        private void UpdateSplashes(Vector3 cameraPosition, bool underCover, float dt)
        {
            if (!splashes)
            {
                return;
            }

            if (underCover || ActiveRainIntensity < .02f)
            {
                return;
            }

            splashTimer -= dt * ActiveRainIntensity;
            if (splashTimer > 0f)
            {
                return;
            }

            splashTimer = .09f;
            Vector3 look = Vector3.ProjectOnPlane(view.transform.forward, Vector3.up).normalized;
            Vector3 center = cameraPosition + look * 4.5f;
            for (int index = 0; index < 4; index++)
            {
                float angle = (float)splashRandom.NextDouble() * 2f * Mathf.PI;
                float radius = Mathf.Sqrt((float)splashRandom.NextDouble()) * 6.5f;
                Vector3 origin = center + new Vector3(Mathf.Cos(angle) * radius, 6f, Mathf.Sin(angle) * radius);
                if (!Physics.Raycast(origin, Vector3.down, out RaycastHit hit, 16f,
                    shelterLayers, QueryTriggerInteraction.Ignore) || hit.collider is not TerrainCollider || hit.normal.y < .88f)
                {
                    continue;
                }

                float lift = terrainStream ? terrainStream.LandRouteHeightOffset(hit.point) : 0f;
                bool inPuddle = IsPuddleHit(hit, lift);
                var drop = new ParticleSystem.EmitParams
                {
                    position = hit.point + Vector3.up * (lift + .025f),
                    startSize = Mathf.Lerp(.13f, .29f, (float)splashRandom.NextDouble()),
                    startColor = new Color(.72f, .79f, .83f, lift > 0f ? .48f : .27f)
                };
                if (inPuddle)
                {
                    drop.startSize *= 1.6f;
                    drop.startLifetime = .38f;
                    drop.startColor = new Color(.76f, .85f, .93f, .68f);
                }

                splashes.Emit(drop, 1);
            }
        }

        internal bool TrySplashFootstep(Vector3 foot, bool running)
        {
            if (!splashes || !terrainStream || puddleLevel <= .08f ||
                !Physics.Raycast(foot + Vector3.up * .25f, Vector3.down, out RaycastHit hit, .65f,
                    shelterLayers, QueryTriggerInteraction.Ignore) || hit.collider is not TerrainCollider)
            {
                return false;
            }

            float lift = terrainStream.LandRouteHeightOffset(hit.point);
            if (!IsPuddleHit(hit, lift))
            {
                return false;
            }

            var splash = new ParticleSystem.EmitParams
            {
                position = hit.point + Vector3.up * (lift + .035f),
                startSize = running ? 1.05f : .75f,
                startLifetime = running ? .48f : .38f,
                startColor = new Color(.80f, .88f, .93f, .88f)
            };
            splashes.Emit(splash, 1);
            return true;
        }

        private bool IsPuddleHit(RaycastHit hit, float lift)
        {
            return lift > 0f && hit.normal.y > .94f &&
                IsInRoadPuddle(terrainStream.ToMapPosition(hit.point), puddleLevel);
        }

        // Match RoadPuddleMask in RouteEdgeLit.shader so nearby splashes can become water ripples.
        private static bool IsInRoadPuddle(Vector2 mapPosition, float level)
        {
            if (level <= .08f)
            {
                return false;
            }

            Vector2 cell = mapPosition / 6f;
            int east = Mathf.FloorToInt(cell.x);
            int north = Mathf.FloorToInt(cell.y);
            uint hash;
            unchecked
            {
                hash = (uint)east * 1664525u ^ (uint)north * 1013904223u;
                hash ^= hash >> 16;
                hash *= 0x7feb352du;
                hash ^= hash >> 15;
            }

            float threshold = Mathf.Lerp(.08f, .57f, ((hash >> 16) & 255u) / 255f);
            float fill = Mathf.Clamp01((level - threshold) / (1f - threshold));
            var center = new Vector2(.35f + .30f * ((hash & 255u) / 255f),
                .35f + .30f * (((hash >> 8) & 255u) / 255f));
            Vector2 offset = (cell - new Vector2(east, north) - center) * 6f;
            offset.x += ((hash & 0x01000000u) == 0u ? -.25f : .25f) * offset.y;
            offset.x /= 1.65f;
            offset.y /= 1.15f;
            return offset.sqrMagnitude < fill;
        }

        private void UpdatePrecipitation(Vector3 wind, Vector3 snowWind, float dt)
        {
            Vector3 cameraPosition = view.transform.position;
            if (Time.time >= nextShelterCheck)
            {
                sheltered = Physics.Raycast(cameraPosition + Vector3.up * .1f, Vector3.up,
                    10f, shelterLayers, QueryTriggerInteraction.Ignore);
                nextShelterCheck = Time.time + .15f;
            }

            bool underCover = sheltered || (driver && driver.IsInTruckCab);
            bool cameraMoved = (cameraPosition - lastCameraPosition).sqrMagnitude > 40f * 40f;
            UpdateSnow(cameraPosition, snowWind, underCover, cameraMoved);
            if (rain)
            {
                if (cameraMoved)
                {
                    rain.Clear(false);
                    if (splashes)
                    {
                        splashes.Clear(false);
                    }
                }

                // Emit upwind so slanted drops still pass through the camera's surroundings.
                rain.transform.position = cameraPosition + Vector3.up * 8f - wind * .32f;
                var velocity = rain.velocityOverLifetime;
                velocity.x = new ParticleSystem.MinMaxCurve(wind.x - .45f, wind.x + .45f);
                velocity.z = new ParticleSystem.MinMaxCurve(wind.z - .45f, wind.z + .45f);

                var emission = rain.emission;
                float intensity = ActiveRainIntensity;
                emission.rateOverTime = underCover ? 0f : intensity * Mathf.Lerp(550f, 5200f, intensity);
                var main = rain.main;
                main.startColor = new ParticleSystem.MinMaxGradient(
                    new Color(.57f, .66f, .73f, Mathf.Lerp(.14f, .29f, intensity)),
                    new Color(.72f, .79f, .83f, Mathf.Lerp(.30f, .56f, intensity)));
                if (underCover && rain.isPlaying)
                {
                    rain.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                }
                else if (!underCover && ActiveRainIntensity > .001f && !rain.isPlaying)
                {
                    rain.Play(false);
                }
            }

            UpdateSplashes(cameraPosition, underCover, dt);
            lastCameraPosition = cameraPosition;
            float audioBlend = 1f - Mathf.Exp(-6f * dt);
            UpdateRainAudio(ActiveRainIntensity, audioBlend, underCover);
            windAudio.volume = Mathf.Lerp(windAudio.volume,
                audioVolume * FoliageWind * (underCover ? .2f : .58f), audioBlend);
        }

        private void UpdateRainAudio(float intensity, float blend, bool underCover)
        {
            int lower = -1, upper = -1;
            for (int index = 0; index < rainLayers.Length; index++)
            {
                if (!rainLayers[index])
                {
                    continue;
                }

                if (RainAudioLevels[index] <= intensity)
                {
                    lower = index;
                }

                if (upper < 0 && RainAudioLevels[index] >= intensity)
                {
                    upper = index;
                }
            }

            if (lower < 0)
            {
                lower = upper;
            }

            if (upper < 0)
            {
                upper = lower;
            }

            float mix = 0f;
            if (lower >= 0 && upper != lower)
            {
                mix = Mathf.InverseLerp(RainAudioLevels[lower], RainAudioLevels[upper], intensity);
            }

            float volume = audioVolume * intensity * (underCover ? .48f : 1f);
            for (int index = 0; index < rainLayers.Length; index++)
            {
                AudioSource source = rainLayers[index];
                if (!source)
                {
                    continue;
                }

                float weight = 0f;
                if (index == lower)
                {
                    weight = 1f - mix;
                }
                else if (index == upper)
                {
                    weight = mix;
                }

                source.volume = Mathf.Lerp(source.volume, volume * weight, blend);
                rainFilters[index].cutoffFrequency = underCover ? 850f : 22000f;
            }
        }

        private void CreateRainLayer(int index, string objectName, AudioClip clip)
        {
            if (!clip)
            {
                return;
            }

            AudioSource source = CreateAmbienceSource(objectName, clip);
            rainLayers[index] = source;
            rainFilters[index] = source.gameObject.AddComponent<AudioLowPassFilter>();
        }

        private AudioSource CreateAmbienceSource(string objectName, AudioClip clip)
        {
            var audioObject = new GameObject(objectName);
            audioObject.transform.SetParent(transform, false);
            var source = audioObject.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.loop = true;
            source.volume = 0f;
            source.outputAudioMixerGroup = audioOutput;
            source.clip = clip;
            source.Play();
            return source;
        }

        private static AudioClip GenerateAmbience(string clipName, bool precipitation)
        {
            // Filter two passes of the same noise so the filter state wraps at the loop boundary.
            const int sampleRate = 24000;
            var samples = new float[sampleRate * 3];
            float low = 0f, smooth = 0f;
            for (int pass = 0; pass < 2; pass++)
            {
                var random = new System.Random(precipitation ? 91 : 131);
                for (int i = 0; i < samples.Length; i++)
                {
                    float noise = (float)(random.NextDouble() * 2.0 - 1.0);
                    low += .012f * (noise - low);
                    smooth += .28f * (noise - smooth);
                    samples[i] = precipitation ? (smooth - low) * .8f : low * 2f;
                }
            }

            var clip = AudioClip.Create(clipName, samples.Length, 1, sampleRate, false);
            clip.SetData(samples, 0);
            return clip;
        }

        private void OnDisable()
        {
            if (Instance != this)
            {
                return;
            }

            Instance = null;
            if (!started)
            {
                return;
            }

            started = false;
            if (!sky || RenderSettings.skybox == sky)
            {
                RenderSettings.skybox = originalSky;
                RenderSettings.fogColor = originalFog;
            }

            FoliageWind = 0f;
            if (terrainStream)
            {
                terrainStream.ApplyGrassWind(0f);
            }

            if (sun)
            {
                sun.intensity = originalSunIntensity;
            }

            Shader.SetGlobalVector(TreeWind, originalTreeWind);
            Shader.SetGlobalFloat(TreeTurbulence, originalTreeTurbulence);
            Shader.SetGlobalFloat(RoadWetness, originalRoadWetness);
            Shader.SetGlobalFloat(SnowCoverage, originalSnowCoverage);
            ClearSnowTracks();
            Shader.SetGlobalFloat(RoadPuddles, originalRoadPuddles);
            if (splashes)
            {
                splashes.gameObject.SetActive(false);
                Destroy(splashes.gameObject);
            }

            splashes = null;
            Destroy(splashMaterial);
            splashMaterial = null;
            if (rain)
            {
                rain.gameObject.SetActive(false);
                Destroy(rain.gameObject);
            }

            rain = null;
            if (snow)
            {
                snow.gameObject.SetActive(false);
                Destroy(snow.gameObject);
            }

            snow = null;
            Destroy(rainMaterial);
            Destroy(sky);
            sky = null;
            rainMaterial = null;
            for (int index = 0; index < rainLayers.Length; index++)
            {
                StopAmbience(rainLayers[index]);
                rainLayers[index] = null;
                rainFilters[index] = null;
            }

            Destroy(generatedRainClip);
            generatedRainClip = null;
            if (windAudio)
            {
                Destroy(windAudio.clip);
                StopAmbience(windAudio);
                windAudio = null;
            }
        }

        private static void StopAmbience(AudioSource source)
        {
            if (source)
            {
                source.Stop();
                Destroy(source.gameObject);
            }
        }
    }
}
