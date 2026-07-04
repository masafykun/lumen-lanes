using System.Collections.Generic;
using UnityEngine;

// LUMEN — a 3D rhythm game whose core is the SUSTAIN, not the tap.
// Notes stream down a 4-lane neon highway toward a strike bar, locked to a 128-BPM conductor.
// Two kinds flow at you:
//   * SPARK — a short orb. Strike it on the line (D/F/J/K, 1-4, or tap the lane).  PERFECT / GOOD.
//   * RIBBON — a long light-string. PRESS as its HEAD hits the bar and HOLD: the ribbon feeds
//     into the strike bar and is "consumed", a rising arpeggio sustains, score ticks up. HOLD all
//     the way to the TAIL to complete it (PERFECT hold). Letting go early still banks the part you
//     held (forgiving GOOD) — only failing to catch a note breaks your combo.
// Signature (distinct from the studio's four tap-based rhythm games): RESONANCE. Every clean
// RIBBON completion charges a RESONANCE meter; fill it and the whole highway blooms into
// RESONANCE mode — 2x score + gold overload — for a few bars. So the game rewards holding the
// light, not just striking it.
//
// 100% code-generated for reliable WebGL with engine stripping disabled (coin-cruiser lesson):
//   * NO Rigidbody / NO colliders — notes are pure Transform-driven; hits are timing-window tests.
//   * Particles / SFX go through Juice (CreatePrimitive-based, strip-safe).
//   * Default scene camera/light are removed and rebuilt so we never double-light or shoot the
//     wrong camera (AutoShot reads Camera.main).
public class LumenLanes : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        Application.runInBackground = true;
        var go = new GameObject("__Lumen");
        go.AddComponent<LumenLanes>();
        DontDestroyOnLoad(go);
    }

    // ---- conductor / chart ----
    const float BPM       = 128f;
    static float BeatDur  => 60f / BPM;            // 0.46875s
    const int   LANES     = 4;
    const float SPACING   = 2.0f;
    const float NOTE_Y    = 0.42f;
    const float HIT_Z     = 0f;                    // strike line
    const float FAR_Z     = 60f;                   // notes spawn / horizon
    const float PAST_Z    = -6f;
    const float TRAVEL    = 2.05f;                 // seconds from spawn -> strike line
    static float Speed    => (FAR_Z - HIT_Z) / TRAVEL;

    // timing windows (seconds)
    const float PERFECT_W = 0.062f;
    const float GOOD_W    = 0.145f;
    const float PASS_W    = 0.16f;                 // un-caught note beyond this = MISS
    const float MAX_DT    = 0.05f;

    // health
    const float HP_MISS   = 0.15f;
    const float HP_PERF   = 0.028f;
    const float HP_GOOD   = 0.012f;
    const float HP_HOLD   = 0.05f;

    enum State { Playing, Over }
    State state = State.Playing;

    // ---- note ----
    class Note
    {
        public Transform tr; public int lane;
        public float hitTime;                      // head arrival at strike bar
        public float holdDur;                      // 0 = spark, >0 = ribbon length in seconds
        public bool  isHold;
        public bool  holding;                      // currently being sustained
        public bool  headJudged;
        public float holdTickT;                    // arpeggio tick accumulator
        public bool  dead;
        public float TailTime => hitTime + holdDur;
    }
    readonly List<Note> notes = new List<Note>();
    readonly Stack<Transform> sparkPool  = new Stack<Transform>();
    readonly Stack<Transform> ribbonPool = new Stack<Transform>();

    // ---- scene refs ----
    Transform cam; Camera camComp;
    Material[] laneMat = new Material[LANES];       // spark material per lane
    Material[] ribbonMat = new Material[LANES];     // ribbon material per lane (per-instance emi)
    Material[] laneGlowMat = new Material[LANES];
    Transform[] laneGlow = new Transform[LANES];
    float[] laneFlash = new float[LANES];
    float[] laneHold  = new float[LANES];           // sustained beam brightness while holding
    float[] laneMiss  = new float[LANES];
    Transform hitBar; Material hitBarMat;
    readonly List<Transform> rungs = new List<Transform>();
    Transform tintQuad;
    Transform floorTr; Material floorMat, divMat;

    TextMesh hudScore, hudInfo, comboText, judgeText, banner, dbg, resLabel;
    Transform hpBack, hpFill, resBack, resFill;

    // ---- run state ----
    float songTime;
    int score, best, combo, maxCombo, level;
    int perfectCount, goodCount, missCount, ribbonsDone;
    float health = 1f;
    float resonance;                                // 0..1 charge
    bool  resMode; float resTimer;
    float comboPunch, judgeTimer, judgeScale; Color judgeColor;
    float beatPulse, resFlash;

    // chart generation
    float genTime; int stepIdx;
    float[] laneFreeTime = new float[LANES];        // lane is busy until this song-time
    int lastPlacedLane = -1;

    // input / attract
    bool attract = true;
    float[] laneScreenX = new float[LANES];
    bool[] pressedPrev = new bool[LANES];
    Note[] activeHold  = new Note[LANES];

    // hud geometry
    float halfH = 5f, halfW = 9f, hudScale = 1f; bool hudPortrait;
    const float HUD_Z = 6f, FOV = 50f;
    Vector3 camVel;
    bool showDbg; float fps;

    // pentatonic scale for melodic hit tones (C major pentatonic, two octaves)
    static readonly float[] Penta = { 523.25f, 587.33f, 659.25f, 783.99f, 880f, 1046.5f, 1174.66f, 1318.5f };
    int holdArpIdx;

    static float[] LaneX = new float[LANES];
    static readonly KeyCode[] KeyA = { KeyCode.D, KeyCode.F, KeyCode.J, KeyCode.K };
    static readonly KeyCode[] KeyB = { KeyCode.Alpha1, KeyCode.Alpha2, KeyCode.Alpha3, KeyCode.Alpha4 };

    static readonly Color[] LaneCol =
    {
        new Color(0.28f, 0.85f, 1f),    // cyan
        new Color(0.65f, 0.5f, 1f),     // violet
        new Color(0.4f, 1f, 0.7f),      // mint
        new Color(1f, 0.72f, 0.28f),    // amber
    };

    // ===================================================================== boot
    void Start()
    {
        foreach (var c in FindObjectsByType<Camera>(FindObjectsSortMode.None)) Destroy(c.gameObject);
        foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None)) Destroy(l.gameObject);

        for (int i = 0; i < LANES; i++) LaneX[i] = (i - (LANES - 1) * 0.5f) * SPACING;   // -3,-1,1,3
        best = PlayerPrefs.GetInt("lumen_best", 0);

        BuildEnvironment();
        BuildMaterials();
        BuildHighway();
        BuildCamera();
        BuildHud();
        ResetRun();
    }

    // ===================================================================== materials
    static Material Mat(Color c, float metallic = 0f, float smooth = 0.4f, bool emissive = false, float emi = 0.7f)
    {
        var sh = Shader.Find("Universal Render Pipeline/Lit");
        if (sh == null) sh = Shader.Find("Standard");
        var m = new Material(sh);
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        if (m.HasProperty("_Color")) m.SetColor("_Color", c);
        if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metallic);
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smooth);
        if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smooth);
        if (emissive && m.HasProperty("_EmissionColor"))
        {
            m.EnableKeyword("_EMISSION");
            m.SetColor("_EmissionColor", c * emi);
        }
        return m;
    }

    static Material AlphaMat(Color c)
    {
        var sh = Shader.Find("Sprites/Default"); if (sh == null) sh = Shader.Find("Unlit/Transparent");
        return new Material(sh) { color = c };
    }

    static void NoCollide(GameObject g) { var c = g.GetComponent<Collider>(); if (c) Destroy(c); }

    void BuildMaterials()
    {
        for (int i = 0; i < LANES; i++)
        {
            laneMat[i]     = Mat(LaneCol[i], 0.1f, 0.7f, true, 1.6f);
            ribbonMat[i]   = Mat(LaneCol[i], 0.0f, 0.75f, true, 1.4f);
            laneGlowMat[i] = Mat(LaneCol[i], 0f, 0.6f, true, 0.4f);
        }
    }

    // ===================================================================== environment
    void BuildEnvironment()
    {
        var sun = new GameObject("Sun").AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.color = new Color(0.72f, 0.8f, 1f);
        sun.intensity = 0.85f;
        sun.transform.rotation = Quaternion.Euler(52f, -18f, 0f);
        sun.shadows = LightShadows.None;

        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
        RenderSettings.ambientSkyColor     = new Color(0.15f, 0.19f, 0.34f);
        RenderSettings.ambientEquatorColor = new Color(0.08f, 0.10f, 0.20f);
        RenderSettings.ambientGroundColor  = new Color(0.02f, 0.03f, 0.07f);

        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Linear;
        RenderSettings.fogColor = new Color(0.02f, 0.02f, 0.06f);
        RenderSettings.fogStartDistance = 36f;
        RenderSettings.fogEndDistance = 66f;
    }

    // ===================================================================== highway
    void BuildHighway()
    {
        float halfSpan = LANES * SPACING * 0.5f;   // 4.0

        var floor = GameObject.CreatePrimitive(PrimitiveType.Quad);
        NoCollide(floor); floor.name = "Floor";
        floor.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
        floor.transform.localScale = new Vector3(halfSpan * 2f + 1.4f, FAR_Z + 16f, 1f);
        floor.transform.position = new Vector3(0f, 0f, (FAR_Z + PAST_Z) * 0.5f);
        floorMat = Mat(new Color(0.04f, 0.05f, 0.11f), 0f, 0.25f, true, 0.25f);
        floor.GetComponent<Renderer>().sharedMaterial = floorMat;
        floorTr = floor.transform;

        divMat = Mat(new Color(0.22f, 0.55f, 0.82f), 0f, 0.7f, true, 1.0f);
        for (int i = 0; i <= LANES; i++)
        {
            float x = (i - LANES * 0.5f) * SPACING;      // -4,-2,0,2,4
            var d = GameObject.CreatePrimitive(PrimitiveType.Cube);
            NoCollide(d); d.name = "Div";
            d.transform.localScale = new Vector3(0.07f, 0.02f, FAR_Z + 14f);
            d.transform.position = new Vector3(x, 0.02f, (FAR_Z + PAST_Z) * 0.5f);
            d.GetComponent<Renderer>().sharedMaterial = divMat;
        }

        for (int i = 0; i < LANES; i++)
        {
            var g = GameObject.CreatePrimitive(PrimitiveType.Quad);
            NoCollide(g); g.name = "LaneGlow";
            g.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            g.transform.localScale = new Vector3(SPACING * 0.92f, 5.0f, 1f);
            g.transform.position = new Vector3(LaneX[i], 0.03f, HIT_Z + 0.6f);
            g.GetComponent<Renderer>().sharedMaterial = laneGlowMat[i];
            laneGlow[i] = g.transform;
        }

        hitBar = GameObject.CreatePrimitive(PrimitiveType.Cube).transform;
        NoCollide(hitBar.gameObject); hitBar.name = "HitBar";
        hitBar.localScale = new Vector3(halfSpan * 2f + 0.5f, 0.16f, 0.42f);
        hitBar.position = new Vector3(0f, 0.12f, HIT_Z);
        hitBarMat = Mat(new Color(1f, 1f, 1f), 0.1f, 0.9f, true, 1.6f);
        hitBar.GetComponent<Renderer>().sharedMaterial = hitBarMat;

        int rungCount = 15;
        var rungMat = Mat(new Color(0.30f, 0.45f, 0.72f), 0f, 0.6f, true, 0.7f);
        float rungSpacing = Speed * BeatDur;
        for (int i = 0; i < rungCount; i++)
        {
            var r = GameObject.CreatePrimitive(PrimitiveType.Cube);
            NoCollide(r); r.name = "Rung";
            r.transform.localScale = new Vector3(halfSpan * 2f + 1.0f, 0.03f, 0.10f);
            r.transform.position = new Vector3(0f, 0.015f, HIT_Z + i * rungSpacing);
            r.GetComponent<Renderer>().sharedMaterial = rungMat;
            rungs.Add(r.transform);
        }
    }

    void BuildCamera()
    {
        var cgo = new GameObject("MainCamera");
        cgo.tag = "MainCamera";
        camComp = cgo.AddComponent<Camera>();
        camComp.clearFlags = CameraClearFlags.SolidColor;
        camComp.backgroundColor = new Color(0.012f, 0.018f, 0.045f);
        camComp.fieldOfView = FOV;
        camComp.farClipPlane = 150f;
        cgo.AddComponent<AudioListener>();
        cam = cgo.transform;
        cam.position = new Vector3(0f, 7.6f, -12.6f);
        cam.rotation = Quaternion.Euler(24f, 0f, 0f);
    }

    // ===================================================================== HUD
    TextMesh MakeText(float size, Color c, TextAnchor anchor, TextAlignment align = TextAlignment.Center)
    {
        var t = new GameObject("T").AddComponent<TextMesh>();
        t.fontSize = 96; t.characterSize = size; t.color = c; t.anchor = anchor; t.alignment = align;
        t.transform.SetParent(cam, false);
        t.transform.localRotation = Quaternion.identity;
        return t;
    }

    Transform MakeBar(Color c, float emi)
    {
        var q = GameObject.CreatePrimitive(PrimitiveType.Quad);
        NoCollide(q);
        q.GetComponent<Renderer>().sharedMaterial = Mat(c, 0f, 0.5f, true, emi);
        q.transform.SetParent(cam, false);
        q.transform.localRotation = Quaternion.identity;
        return q.transform;
    }

    void BuildHud()
    {
        hudScore = MakeText(0.09f, Color.white, TextAnchor.UpperLeft, TextAlignment.Left);
        hudInfo  = MakeText(0.055f, new Color(0.82f, 0.92f, 1f), TextAnchor.UpperRight, TextAlignment.Right);
        comboText = MakeText(0.14f, new Color(0.7f, 0.95f, 1f), TextAnchor.MiddleCenter);
        judgeText = MakeText(0.1f, Color.white, TextAnchor.MiddleCenter);
        banner   = MakeText(0.12f, Color.white, TextAnchor.MiddleCenter);
        resLabel = MakeText(0.045f, new Color(1f, 0.85f, 0.4f), TextAnchor.MiddleCenter);
        dbg      = MakeText(0.04f, new Color(0.6f, 1f, 0.7f), TextAnchor.LowerLeft, TextAlignment.Left);
        dbg.gameObject.SetActive(false);

        hpBack  = MakeBar(new Color(0.18f, 0.05f, 0.08f), 0.2f);
        hpFill  = MakeBar(new Color(0.4f, 1f, 0.7f), 0.8f);
        resBack = MakeBar(new Color(0.10f, 0.09f, 0.03f), 0.2f);
        resFill = MakeBar(new Color(1f, 0.8f, 0.3f), 0.9f);

        var t = GameObject.CreatePrimitive(PrimitiveType.Quad);
        NoCollide(t);
        t.GetComponent<Renderer>().sharedMaterial = AlphaMat(new Color(1f, 0.7f, 0.2f, 0f));
        t.transform.SetParent(cam, false);
        t.transform.localPosition = new Vector3(0f, 0f, HUD_Z + 1.5f);
        t.transform.localScale = new Vector3(90f, 60f, 1f);
        tintQuad = t.transform;

        comboText.text = ""; judgeText.text = ""; banner.text = ""; resLabel.text = "";
        AdjustHud();
    }

    void AdjustHud()
    {
        if (camComp == null) return;
        float aspect = Mathf.Max(0.35f, camComp.aspect);
        halfH = HUD_Z * Mathf.Tan(camComp.fieldOfView * 0.5f * Mathf.Deg2Rad);
        halfW = halfH * aspect;
        hudScale = Mathf.Clamp(halfW / 7f, 0.4f, 1.25f);
        bool portrait = aspect < 0.95f;
        hudPortrait = portrait;
        float ix = halfW * 0.95f, topY = halfH * 0.78f;

        hudScore.transform.localPosition = new Vector3(-ix, topY, HUD_Z); hudScore.characterSize = (portrait ? 0.066f : 0.085f) * hudScale;
        hudInfo.transform.localPosition  = new Vector3( ix, topY, HUD_Z); hudInfo.characterSize  = (portrait ? 0.044f : 0.052f) * hudScale;
        dbg.transform.localPosition      = new Vector3(-ix, -halfH * 0.40f, HUD_Z); dbg.characterSize = 0.038f * hudScale;

        comboText.transform.localPosition = new Vector3(0f, halfH * 0.34f, HUD_Z);
        judgeText.transform.localPosition = new Vector3(0f, halfH * 0.12f, HUD_Z);
        banner.transform.localPosition    = new Vector3(0f, halfH * 0.02f, HUD_Z); banner.characterSize = (portrait ? 0.05f : 0.07f) * hudScale;

        // health strip: very top edge
        float hw = halfW * 1.9f, hh = halfH * 0.026f, hy = halfH * 0.95f;
        hpBack.localPosition = new Vector3(0f, hy, HUD_Z); hpBack.localScale = new Vector3(hw, hh, 1f);
        hpW = hw; hpH = hh; hpY = hy;

        // resonance meter: lower third, centered wide bar
        float rw = halfW * 1.1f, rh = halfH * 0.032f, ry = -halfH * 0.62f;
        resBack.localPosition = new Vector3(0f, ry, HUD_Z); resBack.localScale = new Vector3(rw, rh, 1f);
        resW = rw; resH = rh; resY = ry;
        resLabel.transform.localPosition = new Vector3(0f, ry + rh * 1.9f, HUD_Z);
        resLabel.characterSize = (portrait ? 0.04f : 0.05f) * hudScale;

        RefreshHpBar(); RefreshResBar();
    }

    float hpW, hpH, hpY, resW, resH, resY;
    void RefreshHpBar()
    {
        float f = Mathf.Clamp01(health);
        hpFill.localScale = new Vector3(hpW * f, hpH * 0.8f, 1f);
        hpFill.localPosition = new Vector3(-hpW * 0.5f + hpW * f * 0.5f, hpY, HUD_Z - 0.02f);
        var col = Color.Lerp(new Color(1f, 0.3f, 0.3f), new Color(0.4f, 1f, 0.7f), f);
        SetEmi(hpFill.GetComponent<Renderer>().sharedMaterial, col, 0.8f);
    }

    void RefreshResBar()
    {
        float f = resMode ? Mathf.Clamp01(resTimer / RES_DUR) : Mathf.Clamp01(resonance);
        resFill.localScale = new Vector3(resW * f, resH * 0.78f, 1f);
        resFill.localPosition = new Vector3(-resW * 0.5f + resW * f * 0.5f, resY, HUD_Z - 0.02f);
        Color col = resMode ? new Color(1f, 0.55f, 0.15f) : new Color(1f, 0.8f, 0.3f);
        SetEmi(resFill.GetComponent<Renderer>().sharedMaterial, col, resMode ? 1.6f : 0.9f);
        if (state == State.Playing)
            resLabel.text = resMode ? "★ RESONANCE ★" : "RESONANCE";
        else resLabel.text = "";
    }

    void SetTint(Color c) { tintQuad.GetComponent<Renderer>().sharedMaterial.color = c; }

    const float RES_DUR = 7f;

    // ===================================================================== run reset
    void ResetRun()
    {
        for (int i = notes.Count - 1; i >= 0; i--) ReleaseNoteVisual(notes[i]);
        notes.Clear();

        state = State.Playing;
        songTime = 0f; score = 0; combo = 0; maxCombo = 0; level = 1;
        perfectCount = 0; goodCount = 0; missCount = 0; ribbonsDone = 0;
        health = 1f; resonance = 0f; resMode = false; resTimer = 0f; resFlash = 0f;
        comboPunch = 0f; judgeTimer = 0f; holdArpIdx = 0;
        genTime = 2.4f; stepIdx = 0; lastPlacedLane = -1;
        for (int i = 0; i < LANES; i++) { laneFreeTime[i] = -10f; laneFlash[i] = 0f; laneHold[i] = 0f; laneMiss[i] = 0f; activeHold[i] = null; pressedPrev[i] = false; }

        attract = true;
        SetTint(new Color(1f, 0.7f, 0.2f, 0f));
        comboText.text = ""; judgeText.text = ""; banner.text = "";
        hudScore.gameObject.SetActive(true); hudInfo.gameObject.SetActive(true);
        RefreshHud(); RefreshHpBar(); RefreshResBar();
    }

    // ===================================================================== update
    void Update()
    {
        float dt = Mathf.Min(Time.deltaTime, MAX_DT);
        fps = Mathf.Lerp(fps, 1f / Mathf.Max(0.0001f, Time.deltaTime), 0.1f);

        if (Input.GetKeyDown(KeyCode.F1)) { showDbg = !showDbg; dbg.gameObject.SetActive(showDbg); }

        ComputeLaneScreenX();
        HandleInput();

        if (state == State.Playing) UpdatePlaying(dt);

        UpdateRungs(dt);
        UpdateCameraAndHud(dt);
        UpdateFx(dt);
    }

    void ComputeLaneScreenX()
    {
        if (camComp == null) return;
        for (int i = 0; i < LANES; i++)
        {
            var sp = camComp.WorldToScreenPoint(new Vector3(LaneX[i], NOTE_Y, HIT_Z));
            laneScreenX[i] = sp.x;
        }
    }

    int LaneByScreenX(float x)
    {
        int b = 0; float bd = float.MaxValue;
        for (int i = 0; i < LANES; i++) { float d = Mathf.Abs(x - laneScreenX[i]); if (d < bd) { bd = d; b = i; } }
        return b;
    }

    // ---------------------------------------------------------------- input (press + hold)
    void HandleInput()
    {
        if (state == State.Over)
        {
            if (Input.GetKeyDown(KeyCode.R) || Input.GetKeyDown(KeyCode.Space) ||
                Input.GetMouseButtonDown(0) || AnyTouchBegan())
                ResetRun();
            return;
        }

        // build per-lane pressed state this frame (keyboard held keys + pointer/touch on lane column)
        bool[] pressed = new bool[LANES];
        bool anyKey = false;
        for (int i = 0; i < LANES; i++)
        {
            if (Input.GetKey(KeyA[i]) || Input.GetKey(KeyB[i])) { pressed[i] = true; anyKey = true; }
        }

        if (Input.touchCount > 0)
        {
            for (int i = 0; i < Input.touchCount; i++)
            {
                var t = Input.GetTouch(i);
                if (t.phase == TouchPhase.Canceled || t.phase == TouchPhase.Ended) continue;
                pressed[LaneByScreenX(t.position.x)] = true; anyKey = true;
            }
        }
        else if (Input.GetMouseButton(0))
        {
            pressed[LaneByScreenX(Input.mousePosition.x)] = true; anyKey = true;
        }

        if (anyKey) attract = false;

        // edge-detect per lane -> press / release
        for (int i = 0; i < LANES; i++)
        {
            if (pressed[i] && !pressedPrev[i]) LanePress(i);
            else if (!pressed[i] && pressedPrev[i]) LaneRelease(i);
            pressedPrev[i] = pressed[i];
        }
    }

    bool AnyTouchBegan()
    {
        for (int i = 0; i < Input.touchCount; i++) if (Input.GetTouch(i).phase == TouchPhase.Began) return true;
        return false;
    }

    void LanePress(int lane)
    {
        if (state != State.Playing) return;
        laneFlash[lane] = 1f;

        Note best = null; float bestAbs = float.MaxValue;
        for (int i = 0; i < notes.Count; i++)
        {
            var n = notes[i];
            if (n.dead || n.holding || n.headJudged || n.lane != lane) continue;
            float a = Mathf.Abs(n.hitTime - songTime);
            if (a < bestAbs) { bestAbs = a; best = n; }
        }

        if (best != null && bestAbs <= GOOD_W)
        {
            bool perfect = bestAbs <= PERFECT_W;
            if (best.isHold) BeginHold(best, perfect);
            else            ResolveSpark(best, perfect);
        }
        else
        {
            Juice.Blip(170f, 0.05f, 0.10f);  // dull whiff — no penalty (forgiving)
        }
    }

    void LaneRelease(int lane)
    {
        var n = activeHold[lane];
        if (n == null) return;
        activeHold[lane] = null;
        ResolveRelease(n, false);
    }

    // ---------------------------------------------------------------- playing
    void UpdatePlaying(float dt)
    {
        songTime += dt;
        level = 1 + Mathf.FloorToInt(songTime / 24f);
        GenerateNotes();
        UpdateNotes(dt);
        notes.RemoveAll(n => n.dead);

        if (resMode)
        {
            resTimer -= dt;
            if (resTimer <= 0f) { resMode = false; resonance = 0f; }
        }

        beatPulse = 1f - Mathf.Repeat(songTime, BeatDur) / BeatDur;

        RefreshHud(); RefreshHpBar(); RefreshResBar();

        if (health <= 0f) GameOver();
    }

    // ---------------------------------------------------------------- chart generation
    void GenerateNotes()
    {
        float horizon = songTime + TRAVEL + 0.05f;
        float step = BeatDur * 0.5f;               // eighth-note grid
        int guard = 0;
        while (genTime < horizon && guard++ < 64)
        {
            GenStep(genTime, stepIdx);
            stepIdx++;
            genTime += step;
        }
    }

    void GenStep(float t, int idx)
    {
        float d = Mathf.Clamp01(t / 100f);          // difficulty 0..1 over ~100s
        bool onBeat = (idx % 2 == 0);

        // chance this eighth spawns anything
        float p = onBeat ? (0.58f + 0.34f * d) : (0.06f + 0.36f * d);
        if (Random.value > p) return;

        int lane = PickLane(t, -1);
        if (lane < 0) return;

        // decide ribbon vs spark. Ribbons only start on a beat, and grow more common/longer with d.
        bool ribbon = onBeat && Random.value < (0.22f + 0.30f * d);
        if (ribbon)
        {
            // 1..3 beats long, longer as difficulty climbs
            int beats = 1 + Mathf.FloorToInt(Random.value * (1.9f + d * 1.6f));
            float dur = beats * BeatDur;
            PlaceNote(lane, t, dur);
        }
        else
        {
            PlaceNote(lane, t, 0f);
            // sparse doubles (two-lane chords) at higher difficulty
            if (onBeat && d > 0.4f && Random.value < 0.06f + 0.18f * d)
            {
                int lane2 = PickLane(t, lane);
                if (lane2 >= 0) PlaceNote(lane2, t, 0f);
            }
        }
        lastPlacedLane = lane;
    }

    int PickLane(float t, int exclude)
    {
        int bestLane = -1; float bestW = -1f;
        for (int i = 0; i < LANES; i++)
        {
            if (i == exclude) continue;
            if (t < laneFreeTime[i]) continue;      // lane still busy (spark gap or ribbon body)
            float w = Random.value;
            if (i != lastPlacedLane) w += 0.4f;
            if (w > bestW) { bestW = w; bestLane = i; }
        }
        return bestLane;
    }

    void PlaceNote(int lane, float hitTime, float holdDur)
    {
        // reserve the lane for the note body + a gap so streams stay playable
        laneFreeTime[lane] = hitTime + holdDur + 0.26f;
        var tr = AcquireNote(lane, holdDur > 0f);
        var n = new Note { tr = tr, lane = lane, hitTime = hitTime, holdDur = holdDur, isHold = holdDur > 0f };
        LayoutNote(n);
        notes.Add(n);
    }

    Transform AcquireNote(int lane, bool ribbon)
    {
        Transform t;
        var pool = ribbon ? ribbonPool : sparkPool;
        if (pool.Count > 0) { t = pool.Pop(); t.gameObject.SetActive(true); }
        else { var g = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(g); g.name = ribbon ? "Ribbon" : "Spark"; t = g.transform; }
        t.rotation = Quaternion.identity;
        var r = t.GetComponent<Renderer>();
        if (ribbon) { r.sharedMaterial = ribbonMat[lane]; }
        else        { r.sharedMaterial = laneMat[lane]; }
        return t;
    }

    void ReleaseNoteVisual(Note n)
    {
        if (n.tr == null) return;
        n.tr.gameObject.SetActive(false);
        (n.isHold ? ribbonPool : sparkPool).Push(n.tr);
    }

    // position + scale a note based on current song time
    void LayoutNote(Note n)
    {
        if (n.tr == null) return;
        if (!n.isHold)
        {
            float z = Speed * (n.hitTime - songTime);
            n.tr.position = new Vector3(LaneX[n.lane], NOTE_Y, z);
            n.tr.localScale = new Vector3(1.5f, 0.32f, 0.85f);
            n.tr.Rotate(0f, 0f, 80f * Mathf.Min(Time.deltaTime, MAX_DT), Space.Self);
        }
        else
        {
            // ribbon: near end feeds into the bar (pinned at 0 while holding), far end is the tail
            float nearZ = n.holding ? 0f : Speed * (n.hitTime - songTime);
            float farZ  = Speed * (n.TailTime - songTime);
            if (nearZ < 0f && !n.holding) nearZ = Mathf.Max(nearZ, -1.2f);
            float len = Mathf.Max(0.25f, farZ - nearZ);
            float cz = (nearZ + farZ) * 0.5f;
            n.tr.position = new Vector3(LaneX[n.lane], NOTE_Y, cz);
            n.tr.localScale = new Vector3(1.15f, 0.34f, len);
        }
    }

    // ---------------------------------------------------------------- notes update
    void UpdateNotes(float dt)
    {
        for (int i = 0; i < notes.Count; i++)
        {
            var n = notes[i];
            if (n.dead) continue;

            // -------- attract autopilot: plays every note perfectly, holds included
            if (attract)
            {
                if (!n.isHold)
                {
                    if (n.hitTime - songTime <= 0f) { ResolveSpark(n, true); continue; }
                }
                else
                {
                    if (!n.holding && n.hitTime - songTime <= 0f) BeginHold(n, true);
                }
            }

            // -------- ribbon being held: score ticks + arpeggio, auto-complete at tail
            if (n.holding)
            {
                laneHold[n.lane] = 1f;
                n.holdTickT += dt;
                while (n.holdTickT >= 0.11f)
                {
                    n.holdTickT -= 0.11f;
                    int mult = Multiplier();
                    score += Mathf.RoundToInt(10 * mult * (resMode ? 2f : 1f));
                    holdArpIdx = (holdArpIdx + 1) % Penta.Length;
                    Juice.Blip(Penta[holdArpIdx] * (resMode ? 1.5f : 1f), 0.05f, 0.16f);
                }
                if (songTime >= n.TailTime)
                {
                    activeHold[n.lane] = null;
                    ResolveRelease(n, true);         // held all the way -> perfect completion
                    continue;
                }
            }

            LayoutNote(n);

            // -------- miss: a note whose head slipped past uncaught
            if (!n.holding && !n.headJudged && (n.hitTime - songTime) < -PASS_W)
                Miss(n);
        }
    }

    int Multiplier() { return 1 + Mathf.Min(combo, 80) / 10; }   // 1..9

    // ---------------------------------------------------------------- resolution
    void ResolveSpark(Note n, bool perfect)
    {
        n.dead = true; n.headJudged = true; ReleaseNoteVisual(n);
        combo++; if (combo > maxCombo) maxCombo = combo;
        int mult = Multiplier();
        int pts = Mathf.RoundToInt((perfect ? 120 : 60) * mult * (resMode ? 2f : 1f));
        score += pts;
        health = Mathf.Clamp01(health + (perfect ? HP_PERF : HP_GOOD));
        if (perfect) { perfectCount++; AddResonance(0.05f); } else { goodCount++; AddResonance(0.02f); }
        comboPunch = 1f; laneFlash[n.lane] = 1f;
        PlayComboTone(perfect ? 0.32f : 0.22f);
        if (perfect) Juice.Pop(new Vector3(LaneX[n.lane], NOTE_Y, HIT_Z), LaneCol[n.lane], 8);
        ShowJudge(perfect ? "PERFECT" : "GOOD", perfect ? new Color(1f, 0.95f, 0.45f) : new Color(0.6f, 0.95f, 1f));
        MilestoneCheck(n.lane);
    }

    void BeginHold(Note n, bool perfect)
    {
        n.holding = true; n.headJudged = true; n.holdTickT = 0f;
        activeHold[n.lane] = n;
        combo++; if (combo > maxCombo) maxCombo = combo;
        int mult = Multiplier();
        score += Mathf.RoundToInt((perfect ? 90 : 50) * mult * (resMode ? 2f : 1f));
        if (perfect) perfectCount++; else goodCount++;
        comboPunch = 1f; laneFlash[n.lane] = 1f; laneHold[n.lane] = 1f;
        PlayComboTone(0.30f);
        ShowJudge("HOLD!", new Color(0.8f, 1f, 0.9f));
    }

    // release==true means it completed at the tail (held all the way). false = player let go early.
    void ResolveRelease(Note n, bool completed)
    {
        n.holding = false; n.dead = true; ReleaseNoteVisual(n);
        laneHold[n.lane] = 1f;
        int mult = Multiplier();
        if (completed)
        {
            score += Mathf.RoundToInt(160 * mult * (resMode ? 2f : 1f));
            health = Mathf.Clamp01(health + HP_HOLD);
            ribbonsDone++;
            combo++; if (combo > maxCombo) maxCombo = combo;
            AddResonance(0.22f);
            comboPunch = 1f;
            Juice.Pop(new Vector3(LaneX[n.lane], NOTE_Y, HIT_Z), LaneCol[n.lane], 14);
            PlayComboTone(0.36f);
            ShowJudge("PERFECT HOLD", new Color(1f, 0.9f, 0.4f));
            Juice.Score(new Vector3(LaneX[n.lane], NOTE_Y, HIT_Z));
        }
        else
        {
            // let go early: bank the portion held, keep the combo (forgiving)
            float frac = Mathf.Clamp01((songTime - n.hitTime) / Mathf.Max(0.05f, n.holdDur));
            score += Mathf.RoundToInt(60 * frac * mult * (resMode ? 2f : 1f));
            health = Mathf.Clamp01(health + HP_GOOD);
            AddResonance(0.05f * frac);
            ShowJudge("GOOD", new Color(0.7f, 0.95f, 1f));
            Juice.Blip(Penta[2] * (resMode ? 1.5f : 1f), 0.06f, 0.22f);
        }
    }

    void Miss(Note n)
    {
        n.dead = true; n.headJudged = true; ReleaseNoteVisual(n);
        if (activeHold[n.lane] == n) activeHold[n.lane] = null;
        combo = 0; missCount++;
        health = Mathf.Clamp01(health - HP_MISS);
        laneMiss[n.lane] = 1f;
        resFlash = Mathf.Max(resFlash, 0.4f);
        Juice.Hit();
        ShowJudge("MISS", new Color(1f, 0.4f, 0.45f));
    }

    void AddResonance(float amt)
    {
        if (resMode) return;
        resonance = Mathf.Clamp01(resonance + amt);
        if (resonance >= 1f) IgniteResonance();
    }

    void IgniteResonance()
    {
        resMode = true; resTimer = RES_DUR; resonance = 1f; resFlash = 1f;
        Juice.Score(new Vector3(0f, NOTE_Y, HIT_Z));
        Juice.Blip(659.25f, 0.18f, 0.35f); Juice.Blip(987.77f, 0.2f, 0.3f);
        ShowJudge("RESONANCE!", new Color(1f, 0.85f, 0.35f));
    }

    void PlayComboTone(float vol)
    {
        int s = (combo - 1) % Penta.Length; if (s < 0) s = 0;
        Juice.Blip(Penta[s] * (resMode ? 1.5f : 1f), 0.07f, vol);
    }

    void MilestoneCheck(int lane)
    {
        if (combo > 0 && combo % 25 == 0) { Juice.Score(new Vector3(LaneX[lane], NOTE_Y, HIT_Z)); resFlash = 1f; }
    }

    void ShowJudge(string s, Color c) { judgeText.text = s; judgeColor = c; judgeTimer = 0.5f; judgeScale = 1f; }

    // ---------------------------------------------------------------- game over
    void GameOver()
    {
        state = State.Over;
        if (score > best) { best = score; PlayerPrefs.SetInt("lumen_best", best); PlayerPrefs.Save(); }
        Juice.Lose();
        comboText.text = ""; judgeText.text = ""; resLabel.text = "";
        hudScore.gameObject.SetActive(false); hudInfo.gameObject.SetActive(false);
        banner.text = "GAME OVER\n\nSCORE  " + score + "\nMAX COMBO  " + maxCombo +
                      "\nRIBBONS  " + ribbonsDone + "\nACCURACY  " + Accuracy().ToString("0.0") +
                      "%\nBEST  " + best + "\n\nTAP / R  to retry";
    }

    float Accuracy()
    {
        float tot = perfectCount + goodCount + missCount;
        if (tot < 1f) return 100f;
        return (perfectCount + goodCount * 0.5f) / tot * 100f;
    }

    // ---------------------------------------------------------------- rungs
    void UpdateRungs(float dt)
    {
        float move = (state == State.Playing) ? Speed * dt : Speed * dt * 0.15f;
        float rungSpacing = Speed * BeatDur;
        float total = rungs.Count * rungSpacing;
        for (int i = 0; i < rungs.Count; i++)
        {
            var p = rungs[i].position; p.z -= move;
            if (p.z < PAST_Z) p.z += total;
            rungs[i].position = p;
        }
    }

    // ---------------------------------------------------------------- camera + hud
    void UpdateCameraAndHud(float dt)
    {
        if (camComp == null) return;
        AdjustHud();
        float aspect = Mathf.Max(0.35f, camComp.aspect);
        float zoom = Mathf.Clamp(0.82f / aspect, 1.0f, 2.3f);
        Vector3 want = new Vector3(0f, 7.6f * zoom, -12.6f * zoom);
        cam.position = Vector3.SmoothDamp(cam.position, want, ref camVel, 0.15f);
        cam.rotation = Quaternion.Euler(Mathf.Lerp(24f, 30f, Mathf.InverseLerp(1f, 2.3f, zoom)), 0f, 0f);
    }

    // ---------------------------------------------------------------- fx
    void UpdateFx(float dt)
    {
        float rb = resMode ? 1.4f : 0f;
        float hb = 1.2f + beatPulse * 1.3f + resFlash * 1.5f + rb;
        SetEmi(hitBarMat, resMode ? new Color(1f, 0.85f, 0.5f) : Color.white, hb);
        hitBar.localScale = new Vector3(hitBar.localScale.x, 0.16f, 0.42f * (1f + beatPulse * 0.4f));

        // highway bloom during resonance
        SetEmi(divMat, resMode ? new Color(1f, 0.75f, 0.35f) : new Color(0.22f, 0.55f, 0.82f), (resMode ? 1.7f : 1.0f) + beatPulse * 0.3f);
        if (floorMat != null) SetEmi(floorMat, resMode ? new Color(0.14f, 0.10f, 0.05f) : new Color(0.04f, 0.05f, 0.11f), resMode ? 0.9f : 0.25f);

        for (int i = 0; i < LANES; i++)
        {
            laneFlash[i] = Mathf.Max(0f, laneFlash[i] - dt * 3.5f);
            laneHold[i]  = Mathf.Max(0f, laneHold[i]  - dt * 4.0f);
            laneMiss[i]  = Mathf.Max(0f, laneMiss[i]  - dt * 2.5f);
            float emi = 0.35f + laneFlash[i] * 2.4f + laneHold[i] * 2.0f;
            Color c = laneMiss[i] > 0.01f ? Color.Lerp(LaneCol[i], new Color(1f, 0.15f, 0.2f), laneMiss[i]) : LaneCol[i];
            SetEmi(laneGlowMat[i], c, emi);
            laneGlow[i].localScale = new Vector3(SPACING * 0.92f, 5.0f * (1f + (laneFlash[i] + laneHold[i]) * 0.2f), 1f);
        }

        comboPunch = Mathf.Max(0f, comboPunch - dt * 2.5f);
        resFlash   = Mathf.Max(0f, resFlash   - dt * 1.6f);
        if (combo >= 3 && state == State.Playing)
        {
            comboText.text = (resMode ? "RESONANCE  x" : "COMBO  x") + combo;
            comboText.color = resMode ? new Color(1f, 0.75f, 0.35f) : new Color(0.7f, 0.95f, 1f);
            comboText.characterSize = ((hudPortrait ? 0.06f : 0.09f) + comboPunch * 0.035f) * hudScale;
        }
        else comboText.text = "";

        if (judgeTimer > 0f)
        {
            judgeTimer -= dt;
            judgeScale = Mathf.Lerp(judgeScale, 1.15f, dt * 6f);
            judgeText.characterSize = (hudPortrait ? 0.062f : 0.085f) * hudScale * judgeScale;
            var c = judgeColor; c.a = Mathf.Clamp01(judgeTimer / 0.5f); judgeText.color = c;
            if (judgeTimer <= 0f) judgeText.text = "";
        }

        // screen tint: resonance warm glow, or low-health red
        float resA = (resMode && state == State.Playing) ? 0.08f + resFlash * 0.12f : resFlash * 0.10f;
        float redA = 0f;
        if (state == State.Playing && health < 0.3f) redA = (0.3f - health) * 0.6f;
        if (redA > resA) SetTint(new Color(1f, 0.15f, 0.2f, redA));
        else SetTint(new Color(1f, 0.7f, 0.2f, resA));

        if (showDbg && dbg)
        {
            int held = 0; for (int i = 0; i < LANES; i++) if (activeHold[i] != null) held++;
            dbg.text = string.Format(
                "fps {0:00}  state {1}  song {2:0.0}  lvl {3}\nnotes {4}  poolS {5} poolR {6}  held {7}\ncombo {8} max {9} mult {10}\nhp {11:0.00}  res {12:0.00} mode {13} t{14:0.0}\nP {15} G {16} M {17}  ribbons {18}  acc {19:0.0}%",
                fps, state, songTime, level, notes.Count, sparkPool.Count, ribbonPool.Count, held,
                combo, maxCombo, Multiplier(), health, resonance, resMode, resTimer,
                perfectCount, goodCount, missCount, ribbonsDone, Accuracy());
        }
    }

    static void SetEmi(Material m, Color c, float emi)
    {
        if (m == null) return;
        if (m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", c * emi);
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        if (m.HasProperty("_Color")) m.SetColor("_Color", c);
    }

    void RefreshHud()
    {
        if (hudScore) hudScore.text = "SCORE  " + score;
        if (hudInfo)  hudInfo.text  = "LV " + level + "\nACC " + Accuracy().ToString("0") + "%\nBEST " + best;
    }
}
