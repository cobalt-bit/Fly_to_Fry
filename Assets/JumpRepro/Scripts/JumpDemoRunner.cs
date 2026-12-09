using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Player;
using ScriptableDatas;
using TMPro;
using UnityEngine;

namespace JumpDemo
{
    public enum JumpMethod
    {
        [InspectorName("物理演算（旧方式の再現）")] Physics,
        [InspectorName("速度制御（現在の方式）")] Velocity,
    }

    public enum JumpScenario
    {
        [InspectorName("通常（静止状態から）")] Normal,
        [InspectorName("浮き上がる途中")] Rising,
        [InspectorName("着水した直後")] Landing,
    }

    /// <summary>
    /// 紹介資料用の比較動画のための実験スクリプト（専用シーン JumpDemoScene で使う）。
    /// 同じ「踏み切る場面の並び」を、方式だけ変えて自動で実行する。
    ///  ・速度制御: 既存の JumpAnimator（現在のゲームと同じコード）をそのまま使う
    ///  ・物理演算: ForceMode2D.Impulse で上向きの力を1回加えるだけ（旧方式の再現）
    /// 上昇中の2度押しはしない。障害物・UI・デバッグ表示はシーンに存在しない。
    /// </summary>
    public class JumpDemoRunner : MonoBehaviour
    {
        [Header("方式")]
        public JumpMethod method = JumpMethod.Physics;
        [Tooltip("物理演算方式の力積 (ForceMode2D.Impulse)。平均的な沈み具合で現在の方式と同じ高さ(+2.8)になる値")]
        [Min(0)] public float physicsImpulse = 22f;
        public PlayerMoveData moveData;           // 現在のジャンプ設定 (height 2.8 など)
        public PlayerBaseYDataScript baseY;       // 油面の高さ

        [Header("進行")]
        public float forwardSpeed = 1.4f;
        [Min(1)] public int cycles = 3;           // (通常→浮き上がり中→着水直後) を何回繰り返すか
        [Tooltip("1サイクルの踏み切る場面の並び。両方式で同じ並びを使う")]
        public JumpScenario[] cycleSequence = { JumpScenario.Normal, JumpScenario.Rising, JumpScenario.Landing };
        public float startDelay = 1.0f;
        public float tailSeconds = 1.5f;
        [Tooltip("浮き上がる途中: 上向き速度がこの値以上になったら押す (m/s)")]
        public float risingSpeedThreshold = 2.0f;
        public bool stopPlayOnFinish = true;
        public bool recordCsv = true;

        [Header("表示")]
        public TMP_FontAsset labelFont;
        public TextMeshPro banner;
        public Camera viewCamera;
        [Tooltip("0以上なら、その秒数でプレビューPNGを保存する(確認用)")]
        public float previewAtSeconds = -1f;

        public static bool Finished { get; private set; }

        class Row
        {
            public int index; public JumpScenario scenario;
            public float time, x, y, depth, velX, velY, forceY, apexY, apexX, apexTime, endX;
        }

        Rigidbody2D rb;
        IsLandingManeger landing;
        JumpAnimator jumper;
        float surfaceY, mass;
        bool physicsLocked;
        readonly List<Row> rows = new List<Row>();
        Row cur; bool tracking, leftOil;
        LineRenderer curLine; int curPoints;
        Material lineMat;
        Transform trailRoot;
        string csvPath;
        float t0;

        static readonly Color ColNormal = new Color(0.85f, 0.95f, 1f, 0.95f);
        static readonly Color ColRising = new Color(1f, 0.55f, 0.1f, 0.95f);
        static readonly Color ColLanding = new Color(1f, 0.25f, 0.75f, 0.95f);

        void Awake()
        {
            QualitySettings.vSyncCount = 0;          // 録画時に垂直同期待ちでフレームが遅くならないようにする
            Application.targetFrameRate = -1;
#if UNITY_EDITOR
            ApplyEditorRequest();
#endif
            rb = GetComponent<Rigidbody2D>();
            landing = GetComponent<IsLandingManeger>();
            mass = rb.mass;
            surfaceY = baseY.surfaceHeight;
        }

        void Start()
        {
            jumper = new JumpAnimator(moveData.jump, transform, rb, surfaceY);
            lineMat = new Material(Shader.Find("Sprites/Default"));
            trailRoot = new GameObject("Trails").transform;
            SetBanner();
            BuildTargetLine();
            t0 = Time.time;
            StartCoroutine(Run());
        }

        void SetBanner()
        {
            if (banner == null) return;
            bool phys = method == JumpMethod.Physics;
            banner.text = phys ? "物理演算（旧方式の再現）" : "速度制御（現在の方式）";
            banner.color = phys ? new Color(1f, 0.6f, 0.2f) : new Color(0.4f, 0.85f, 1f);
        }

        void FixedUpdate()
        {
            // 一定の速度で前に進む（縦方向は物理演算に任せる）
            rb.linearVelocity = new Vector2(forwardSpeed, rb.linearVelocity.y);

            if (!tracking) return;
            float y = rb.position.y;
            if (y > cur.apexY) { cur.apexY = y; cur.apexX = rb.position.x; cur.apexTime = Time.time - cur.time; }
            if (!landing.isLanding) leftOil = true;
            else if (leftOil) EndTracking();
            else if (Time.time - cur.time > 5f) EndTracking();
        }

        void LateUpdate()
        {
            UpdateLabels();
            HideBubbles();
            if (tracking && curLine != null)
            {
                curLine.positionCount = ++curPoints;
                curLine.SetPosition(curPoints - 1, transform.position);
            }
        }

        // ---------------- 進行 ----------------
        IEnumerator Run()
        {
            yield return new WaitForSeconds(startDelay);
            for (int c = 0; c < cycles; c++)
            {
                foreach (var sc in cycleSequence)
                {
                    yield return WaitFor(sc);
                    DoJump(sc);
                }
            }
            float t = 0;
            while (tracking && t < 6f) { t += Time.deltaTime; yield return null; }
            EndTracking();
            yield return new WaitForSeconds(tailSeconds);
            SaveCsv();
            Finished = true;
            Debug.Log($"[JumpDemo] 完了 {method}: {rows.Count}回, {Time.time - t0:F1}秒 -> {csvPath}");
#if UNITY_EDITOR
            if (stopPlayOnFinish) UnityEditor.EditorApplication.isPlaying = false;
#endif
        }

        bool Busy => jumper.isJumping || physicsLocked;

        IEnumerator WaitFor(JumpScenario sc)
        {
            switch (sc)
            {
                case JumpScenario.Normal:
                    // 着水して落ち着く(上下速度がほぼ0)まで待つ
                    {
                        float still = 0; float t = 0;
                        while (still < 0.5f && t < 6f)
                        {
                            yield return new WaitForFixedUpdate();
                            t += Time.fixedDeltaTime;
                            bool ok = landing.isLanding && !Busy && Mathf.Abs(rb.linearVelocity.y) < 0.5f;
                            still = ok ? still + Time.fixedDeltaTime : 0;
                        }
                    }
                    break;

                case JumpScenario.Rising:
                    // 空中→着水→沈み込み→浮き上がり。上向き速度が最大(ピーク)を越えた瞬間に押す
                    {
                        bool wasAir = false; float t = 0, peak = 0;
                        while (t < 6f)
                        {
                            yield return new WaitForFixedUpdate();
                            t += Time.fixedDeltaTime;
                            float vy = rb.linearVelocity.y;
                            if (!landing.isLanding) { wasAir = true; peak = 0; }
                            else if (wasAir && !Busy)
                            {
                                peak = Mathf.Max(peak, vy);
                                if (peak >= risingSpeedThreshold && vy < peak * 0.97f) yield break;
                            }
                        }
                    }
                    break;

                case JumpScenario.Landing:
                    // 空中にいた後、油に入った最初のステップで押す
                    {
                        bool wasAir = false; float t = 0;
                        while (t < 6f)
                        {
                            yield return new WaitForFixedUpdate();
                            t += Time.fixedDeltaTime;
                            if (!landing.isLanding) wasAir = true;
                            else if (wasAir && !Busy) yield break;
                        }
                    }
                    break;
            }
        }

        // ---------------- ジャンプ ----------------
        void DoJump(JumpScenario sc)
        {
            if (!landing.isLanding || Busy) return;
            if (tracking) EndTracking();

            cur = new Row
            {
                index = rows.Count + 1, scenario = sc, time = Time.time - t0,
                x = transform.position.x, y = transform.position.y,
                velX = rb.linearVelocity.x, velY = rb.linearVelocity.y,
            };
            cur.depth = surfaceY - cur.y;
            cur.apexY = cur.y; cur.apexX = cur.x;

            if (method == JumpMethod.Physics)
            {
                // 旧方式: 重力・浮力はそのまま、上向きの力積を1回だけ加える
                cur.forceY = physicsImpulse;
                rb.AddForce(Vector2.up * physicsImpulse, ForceMode2D.Impulse);
                StartCoroutine(PhysicsLock());
            }
            else
            {
                jumper.CallJump();   // 現在のゲームと同じ速度制御ジャンプ
            }

            tracking = true; leftOil = false;
            BeginLine(sc);
        }

        // 速度制御の「ジャンプ中」と同じ長さだけ次の押下を待つ(条件を揃える)
        IEnumerator PhysicsLock()
        {
            physicsLocked = true;
            yield return new WaitForSeconds(moveData.jump.timeToVertex + moveData.jump.timeToSus);
            physicsLocked = false;
        }

        void EndTracking()
        {
            if (!tracking) return;
            tracking = false;
            cur.endX = transform.position.x;
            rows.Add(cur);
            AddLabel(cur);
            Debug.Log($"[JumpDemo] #{cur.index} {cur.scenario} depth={cur.depth:F2} vy={cur.velY:F2} apex={cur.apexY - surfaceY:F2}");
        }

        // ---------------- 軌跡・目標線・ラベル ----------------
        static Color LabelColorOf(JumpScenario sc) => sc == JumpScenario.Rising ? new Color(1f, 0.78f, 0.35f) : sc == JumpScenario.Landing ? new Color(1f, 0.6f, 0.92f) : Color.white;
        static Color ColorOf(JumpScenario sc) => sc == JumpScenario.Rising ? ColRising : sc == JumpScenario.Landing ? ColLanding : ColNormal;

        void BeginLine(JumpScenario sc)
        {
            curLine = MakeLine("Jump" + cur.index, ColorOf(sc), 0.07f);
            curLine.positionCount = 0; curPoints = 0;
        }

        LineRenderer MakeLine(string name, Color c, float width)
        {
            var go = new GameObject(name);
            go.transform.SetParent(trailRoot, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = true; lr.material = lineMat;
            lr.startColor = lr.endColor = c;
            lr.startWidth = lr.endWidth = width;
            lr.numCapVertices = 3; lr.sortingOrder = 100;
            return lr;
        }

        // 狙った高さ(油面+設計高さ)の緑の破線
        void BuildTargetLine()
        {
            float y = surfaceY + moveData.jump.height;
            var root = new GameObject("TargetHeightDashed").transform;
            var green = new Color(0.25f, 1f, 0.35f, 0.95f);
            float x0 = transform.position.x - 14, x1 = transform.position.x + forwardSpeed * 40 + 14;
            const float dash = 0.35f, gap = 0.25f;
            for (float x = x0; x < x1; x += dash + gap)
            {
                var lr = MakeLine("d", green, 0.05f);
                lr.transform.SetParent(root, false);
                lr.numCapVertices = 0; lr.sortingOrder = 90;
                lr.positionCount = 2;
                lr.SetPosition(0, new Vector3(x, y, 0));
                lr.SetPosition(1, new Vector3(x + dash, y, 0));
            }
        }

        // 油の泡(装飾の粒子)は、ソート順を変えてもラベルの文字より手前に描かれて読みにくくなるため、この比較動画では非表示にする。
        float nextBubbleScan;
        void HideBubbles()
        {
            if (Time.time < nextBubbleScan) return;
            nextBubbleScan = Time.time + 0.5f;   // 油は前方に先読みして生成されるので、画面に入る前に消せる
            foreach (var p in FindObjectsByType<ParticleSystemRenderer>(FindObjectsSortMode.None)) p.enabled = false;
        }

        // ---------------- 場面ラベル ----------------
        // 配置の方針: 軌跡は画面の上〜中ほどを通るので、ラベルは軌跡の通らない「油の帯」(画面の下端)に、
        // そのジャンプの真下(踏み切りと着地の中間)に置く。隣のラベルと重なるときは2段目に回す。
        // 画面の左端に近づいたラベルは、切れる前に薄くして消す。
        class LabelItem
        {
            public GameObject go; public TextMeshPro tm; public SpriteRenderer plate;
            public float centerX, halfW, row;
        }
        readonly List<LabelItem> labels = new List<LabelItem>();
        static readonly float[] LabelRows = { -3.75f, -4.45f };   // 油面(-3)からの下向きの段(ワールド座標)
        const float LabelPlateAlpha = 0.88f, LabelFadeWidth = 0.8f;

        void AddLabel(Row r)
        {
            if (labelFont == null) return;
            var go = new GameObject("Label" + r.index);
            go.transform.SetParent(trailRoot, false);
            var tm = go.AddComponent<TextMeshPro>();
            tm.font = labelFont;
            tm.text = r.scenario == JumpScenario.Rising ? "浮き上がり中" : r.scenario == JumpScenario.Landing ? "着水直後" : "通常";
            tm.fontSize = 4f; tm.alignment = TextAlignmentOptions.Center;
            tm.textWrappingMode = TextWrappingModes.NoWrap;
            tm.color = LabelColorOf(r.scenario);
            tm.sortingOrder = 1000;   // 油の泡より手前
            tm.ForceMeshUpdate();
            var b = tm.textBounds;
            float w = b.size.x + 0.5f, h = b.size.y + 0.25f;
            float cx = (r.x + r.endX) * 0.5f;

            // 隣のラベルと重ならない段を選ぶ(どれも重なるときは、いちばん余裕のある段)
            int bestRow = 0; float bestClear = float.NegativeInfinity;
            for (int i = 0; i < LabelRows.Length; i++)
            {
                float clear = float.PositiveInfinity;
                foreach (var l in labels)
                    if (Mathf.Approximately(l.row, LabelRows[i]))
                        clear = Mathf.Min(clear, Mathf.Abs(l.centerX - cx) - (l.halfW + w * 0.5f));
                if (clear > bestClear) { bestClear = clear; bestRow = i; }
                if (clear > 0.15f) { bestRow = i; break; }
            }
            go.transform.position = new Vector3(cx, LabelRows[bestRow], 0);

            // 文字の下に半透明の暗い板を敷いて、背景の絵の上でも読めるようにする(縁取りではない)
            var plate = new GameObject("Plate");
            plate.transform.SetParent(go.transform, false);
            plate.transform.localPosition = b.center;
            plate.transform.localScale = new Vector3(w, h, 1f);
            var sr = plate.AddComponent<SpriteRenderer>();
            sr.sprite = Sprite.Create(Texture2D.whiteTexture, new Rect(0, 0, Texture2D.whiteTexture.width, Texture2D.whiteTexture.height), new Vector2(0.5f, 0.5f), Texture2D.whiteTexture.width);
            sr.color = new Color(0f, 0f, 0f, LabelPlateAlpha);
            sr.sortingOrder = 990;   // 油の泡より手前(ラベルは軌跡の通らない油の帯にあるので、軌跡とは重ならない)
            labels.Add(new LabelItem { go = go, tm = tm, plate = sr, centerX = cx, halfW = w * 0.5f, row = LabelRows[bestRow] });
        }

        void UpdateLabels()
        {
            if (viewCamera == null || labels.Count == 0) return;
            float viewLeft = viewCamera.transform.position.x - viewCamera.orthographicSize * JumpDemoCamera.ViewAspect;
            for (int i = labels.Count - 1; i >= 0; i--)
            {
                var l = labels[i];
                float a = Mathf.Clamp01((l.centerX - l.halfW - viewLeft) / LabelFadeWidth);   // 左端から LabelFadeWidth の間で薄くする
                if (a <= 0f) { Destroy(l.go); labels.RemoveAt(i); continue; }
                var c = l.tm.color; c.a = a; l.tm.color = c;
                l.plate.color = new Color(0f, 0f, 0f, LabelPlateAlpha * a);
            }
        }

        // ---------------- CSV ----------------
        void SaveCsv()
        {
            if (!recordCsv || rows.Count == 0) return;
            string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "JumpRepro", "Demo"));
            Directory.CreateDirectory(dir);
            csvPath = Path.Combine(dir, $"demo_{method}.csv");
            var ci = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.AppendLine("method,jump_index,scenario,time_s,takeoff_x,takeoff_y,depth_at_takeoff,vel_x,vel_y,force_y,apex_y,apex_height,physics_hz");
            foreach (var r in rows)
                sb.AppendLine(string.Join(",", method, r.index, r.scenario,
                    r.time.ToString("F2", ci), r.x.ToString("F3", ci), r.y.ToString("F3", ci), r.depth.ToString("F3", ci),
                    r.velX.ToString("F3", ci), r.velY.ToString("F3", ci), r.forceY.ToString("F2", ci),
                    r.apexY.ToString("F3", ci), (r.apexY - surfaceY).ToString("F3", ci), (1f / Time.fixedDeltaTime).ToString("F0", ci)));
            File.WriteAllText(csvPath, sb.ToString(), new UTF8Encoding(false));
        }

        // ---------------- エディター用 ----------------
#if UNITY_EDITOR
        void ApplyEditorRequest()
        {
            string m = UnityEditor.EditorPrefs.GetString("JumpDemo.Method", "");
            if (!string.IsNullOrEmpty(m))
            {
                method = m == "Velocity" ? JumpMethod.Velocity : JumpMethod.Physics;
                UnityEditor.EditorPrefs.DeleteKey("JumpDemo.Method");
            }
            float imp = UnityEditor.EditorPrefs.GetFloat("JumpDemo.Impulse", -1f);
            if (imp > 0) physicsImpulse = imp;
            float snap = UnityEditor.EditorPrefs.GetFloat("JumpDemo.Preview", -1f);
            if (snap >= 0) { previewAtSeconds = snap; UnityEditor.EditorPrefs.DeleteKey("JumpDemo.Preview"); }
        }

        void Update()
        {
            if (previewAtSeconds >= 0 && Time.time - t0 >= previewAtSeconds)
            {
                previewAtSeconds = -1;
                SavePreview();
            }
        }

        void SavePreview()
        {
            var cam = viewCamera != null ? viewCamera : Camera.main;
            var rt = new RenderTexture(960, 1080, 24);
            cam.targetTexture = rt; cam.Render(); cam.targetTexture = null;
            RenderTexture.active = rt;
            var tex = new Texture2D(960, 1080, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, 960, 1080), 0, 0); tex.Apply();
            RenderTexture.active = null;
            string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "JumpRepro", "Demo"));
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, $"preview_{method}_{(int)(Time.time - t0)}s.png"), tex.EncodeToPNG());
            UnityEngine.Object.Destroy(rt); UnityEngine.Object.Destroy(tex);
        }
#endif
    }

}
