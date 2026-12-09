using System;
using System.Diagnostics;
using System.IO;
using TMPro;
using UnityEditor;
using UnityEditor.Recorder;
using UnityEditor.Media;
using UnityEditor.Recorder.Input;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using ScriptableDatas;
using Debug = UnityEngine.Debug;

namespace JumpDemo.EditorTools
{
    /// <summary>
    /// Tools/Jump Demo: 専用シーンの作成、方式ごとの実行、Unity Recorder での録画。
    /// 既存の SampleScene やゲーム本体のスクリプトは変更しない。
    /// </summary>
    [InitializeOnLoad]
    public static class JumpDemoMenu
    {
        const string ScenePath = "Assets/JumpRepro/Scenes/JumpDemoScene.unity";
        const int VideoW = 960, VideoH = 1080;      // 2本を左右に並べると 1920x1080 になる
        // 画面の範囲(ワールド座標): 下端 -4.9 / 上端 5.9。台所の絵の上端が約 4.6 なので、上の黒い帯は約 1.3 だけ(方式名の表示用)。
        // 物理演算の一番高いジャンプ(頂点 約 +2.5)とラベルがすべて収まる。
        const float ViewSize = 5.4f, ViewCenterY = 0.5f;
        // 出力は30fps(録画した60fpsの画像を1つおきに使う)。60fpsだと1フレームあたりのビットが足りず、映像が荒れて残像が出る
        const int OutFps = 30, FrameStep = 2;
        const string KeepFramesKey = "JumpDemo.KeepFrames";
        const string QueueKey = "JumpDemo.Queue", RecordKey = "JumpDemo.Record", CurrentKey = "JumpDemo.Current", BatchKey = "JumpDemo.Batch";
        static RecorderController controller;

        static JumpDemoMenu() { EditorApplication.playModeStateChanged += OnPlayModeChanged; }

        static string Root => Path.GetFullPath(Path.Combine(Application.dataPath, "..", "JumpRepro"));
        static string DemoDir => Path.Combine(Root, "Demo");

        // ------------------------------------------------------------ シーン作成
        [MenuItem("Tools/Jump Demo/1. Create Scene")]
        public static void CreateScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // カメラ (縦長 960x1080 で録画。縦 14 ユニットぶん見える)
            var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
            var cam = camGo.AddComponent<Camera>();
            cam.orthographic = true; cam.orthographicSize = ViewSize;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.12f, 0.1f, 0.1f, 1f);
            camGo.transform.position = new Vector3(0, ViewCenterY, -10f);
            var camData = camGo.AddComponent<UniversalAdditionalCameraData>();
            camData.renderPostProcessing = true;
            camData.antialiasing = AntialiasingMode.None;

            // ライト / ボリューム (ゲーム本体と同じ見た目)
            var lightGo = new GameObject("Global Light 2D");
            var light = lightGo.AddComponent<Light2D>();
            light.lightType = Light2D.LightType.Global;
            var volGo = new GameObject("Global Volume");
            var vol = volGo.AddComponent<Volume>();
            vol.isGlobal = true;
            vol.sharedProfile = AssetDatabase.LoadAssetAtPath<VolumeProfile>("Assets/Scenes/SampleScene/Global Volume Profile.asset");

            // 背景 (台所) と油。障害物・UIは置かない
            var bg = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/daidokoro.prefab");
            var oil = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Oil.prefab");
            // ゲーム本体と同じ連続配置: 最初の1枚を置き、あとは PlaceByMovement 系がプレイヤーの進行に合わせて前方に生成する
            var bg0 = (GameObject)PrefabUtility.InstantiatePrefab(bg);
            bg0.transform.position = Vector3.zero;
            var oil0 = (GameObject)PrefabUtility.InstantiatePrefab(oil);
            // 油プレハブのルートは RectTransform なので anchoredPosition で置く(ゲーム本体のシーンと同じ y=-4.5)
            ((RectTransform)oil0.transform).anchoredPosition = new Vector2(0f, -4.5f);

            var oilPlacer = new GameObject("Oil Place Maneger").AddComponent<OilPlacer>();
            oilPlacer.placedObject = oil;
            SetPlacer(oilPlacer, 20f, 25f, 20f, oil0.transform);
            var bgPlacer = new GameObject("BackScreenPlaceManeger").AddComponent<PlaceByMovement>();
            bgPlacer.placedObject = bg;
            SetPlacer(bgPlacer, 25f, 30f, 20f, bg0.transform);

            // プレイヤー (頭なしエビフライ。PlayerMover は外す = デバッグ表示・入力処理なし)
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Frieds/Player/None-head fried Shrimp.prefab");
            var player = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            PrefabUtility.UnpackPrefabInstance(player, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            var pm = player.GetComponent<Player.PlayerMover>();
            if (pm != null) UnityEngine.Object.DestroyImmediate(pm);
            player.transform.position = new Vector3(-4f, -4.69f, 0);

            // 背景プレハブ(PlayerFollower)がプレイヤーを探すための入れ物
            var searcher = new GameObject("PlayerSearcher").AddComponent<Player.PlayerSearcher>();
            searcher.player = player;

            // 画面上部の方式表示 (カメラの子。ワールド空間なので解像度に依存しない)
            var font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>("Assets/Fonts/TanukiMagic SDF.asset");
            var bannerGo = new GameObject("MethodBanner");
            bannerGo.transform.SetParent(camGo.transform, false);
            bannerGo.transform.localPosition = new Vector3(0, ViewSize - 0.65f, 10f);
            var banner = bannerGo.AddComponent<TextMeshPro>();
            banner.font = font; banner.fontSize = 5f; banner.alignment = TextAlignmentOptions.Center;
            banner.textWrappingMode = TextWrappingModes.NoWrap;
            banner.rectTransform.sizeDelta = new Vector2(9f, 1.2f);
            banner.sortingOrder = 200;
            banner.text = "物理演算（旧方式の再現）";

            // カメラ追従と実験スクリプト
            var follow = camGo.AddComponent<JumpDemoCamera>();
            follow.target = player.transform;
            follow.fixedY = ViewCenterY;
            var runner = player.AddComponent<JumpDemoRunner>();
            runner.moveData = AssetDatabase.LoadAssetAtPath<PlayerMoveData>("Assets/ScriptableObjects/Player/None-head Fried Shrimp Data.asset");
            runner.baseY = AssetDatabase.LoadAssetAtPath<PlayerBaseYDataScript>("Assets/ScriptableObjects/Player/PlayerBaseYData.asset");
            runner.labelFont = font; runner.banner = banner; runner.viewCamera = cam;

            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
            EditorSceneManager.SaveScene(scene, ScenePath);
            Debug.Log("[JumpDemo] シーンを作成しました: " + ScenePath);
        }

        static void SetPlacer(PlaceByMovement p, float interval, float ahead, float behind, Transform offsetTarget)
        {
            var so = new SerializedObject(p);
            so.FindProperty("interval").floatValue = interval;
            so.FindProperty("aheadOffset").floatValue = ahead;
            so.FindProperty("behindOffset").floatValue = behind;
            so.FindProperty("offsetTarget").objectReferenceValue = offsetTarget;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        // ------------------------------------------------------------ 実行・録画
        [MenuItem("Tools/Jump Demo/2. Run Physics (no recording)")]
        static void RunPhysics() => Begin("Physics", false, null, -1);
        [MenuItem("Tools/Jump Demo/2. Run Velocity (no recording)")]
        static void RunVelocity() => Begin("Velocity", false, null, -1);
        [MenuItem("Tools/Jump Demo/3. Record Both (Physics -> Velocity)")]
        static void RecordBoth() => Begin("Physics", true, "Velocity", -1);
        [MenuItem("Tools/Jump Demo/3. Record Physics only")]
        static void RecordPhysics() => Begin("Physics", true, null, -1);
        [MenuItem("Tools/Jump Demo/3. Record Velocity only")]
        static void RecordVelocity() => Begin("Velocity", true, null, -1);
        [MenuItem("Tools/Jump Demo/Open Output Folder")]
        static void OpenFolder() { Directory.CreateDirectory(DemoDir); EditorUtility.RevealInFinder(DemoDir); }

        // コマンドライン用 (-batchmode)
        public static void BatchCreateScene() { CreateScene(); EditorApplication.Exit(0); }
        public static void BatchPhysics() => BatchBegin("Physics", false, null, -1);
        public static void BatchVelocity() => BatchBegin("Velocity", false, null, -1);
        public static void BatchPreviewPhysics() => BatchBegin("Physics", false, null, 8);
        public static void BatchPreviewVelocity() => BatchBegin("Velocity", false, null, 8);
        public static void BatchRecordBoth() => BatchBegin("Physics", true, "Velocity", -1);

        static void BatchBegin(string method, bool record, string next, float preview)
        {
            SessionState.SetBool(BatchKey, true);
            string[] a = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(a, "-jumpDemoImpulse");
            if (i >= 0 && i + 1 < a.Length)
                EditorPrefs.SetFloat("JumpDemo.Impulse", float.Parse(a[i + 1], System.Globalization.CultureInfo.InvariantCulture));
            Begin(method, record, next, preview);
        }

        static void Begin(string method, bool record, string next, float preview)
        {
            if (EditorApplication.isPlaying) { EditorUtility.DisplayDialog("Jump Demo", "再生を止めてから実行してください。", "OK"); return; }
            if (!SessionState.GetBool(BatchKey, false) && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            if (!File.Exists(ScenePath)) CreateScene();
            EditorSceneManager.OpenScene(ScenePath);
            EditorPrefs.SetString("JumpDemo.Method", method);
            if (preview >= 0) EditorPrefs.SetFloat("JumpDemo.Preview", preview);
            SessionState.SetBool(RecordKey, record);
            SessionState.SetString(CurrentKey, method);
            SessionState.SetString(QueueKey, next ?? "");
            EditorApplication.EnterPlaymode();
        }

        static void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.EnteredPlayMode)
            {
                if (SessionState.GetBool(RecordKey, false)) StartRecorder(SessionState.GetString(CurrentKey, "run"));
            }
            else if (state == PlayModeStateChange.ExitingPlayMode)
            {
                StopRecorder();
            }
            else if (state == PlayModeStateChange.EnteredEditMode)
            {
                string next = SessionState.GetString(QueueKey, "");
                if (!string.IsNullOrEmpty(next))
                {
                    SessionState.SetString(QueueKey, "");
                    EditorApplication.delayCall += () => Begin(next, SessionState.GetBool(RecordKey, false), null, -1);
                }
                else
                {
                    if (SessionState.GetBool(RecordKey, false)) EditorApplication.delayCall += BuildVideos;
                    if (SessionState.GetBool(BatchKey, false)) EditorApplication.delayCall += () => EditorApplication.Exit(0);
                }
            }
        }

        static string FramesDir(string method) => Path.Combine(DemoDir, "frames_" + method);

        // 画像連番(JPEG)で録画する。Unity Recorder の動画(MP4)出力は遅いが、画像連番は約60fpsで録れる。
        // MP4 への組み立ては BuildVideos() が Unity 内蔵のエンコーダーで行う(ffmpeg 不要)。
        static void StartRecorder(string method)
        {
            string dir = FramesDir(method);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);

            var settings = ScriptableObject.CreateInstance<RecorderControllerSettings>();
            var img = ScriptableObject.CreateInstance<ImageRecorderSettings>();
            img.name = "JumpDemo_" + method;
            img.Enabled = true;
            img.OutputFormat = ImageRecorderSettings.ImageRecorderOutputFormat.JPEG;
            img.JpegQuality = 95;
            // Game ビューは小さいと拡大されて荒れるので、メインカメラを指定サイズで直接描画して録画する
            img.imageInputSettings = new CameraInputSettings { Source = ImageSource.MainCamera, OutputWidth = VideoW, OutputHeight = VideoH, CaptureUI = false };
            img.OutputFile = dir.Replace("\\", "/") + "/f_<Frame>";
            settings.AddRecorderSettings(img);
            settings.SetRecordModeToManual();
            settings.FrameRate = 60f;
            settings.CapFrameRate = true;
            RecorderOptions.VerboseMode = false;
            controller = new RecorderController(settings);
            controller.PrepareRecording();
            controller.StartRecording();
        }

        static void StopRecorder()
        {
            if (controller != null && controller.IsRecording()) controller.StopRecording();
            controller = null;
        }

        // ------------------------------------------------------------ MP4 の組み立て (Unity 内蔵エンコーダー)
        static string[] SortedFrames(string method)
        {
            string dir = FramesDir(method);
            if (!Directory.Exists(dir)) return new string[0];
            var files = Directory.GetFiles(dir, "*.jpg");
            Array.Sort(files, (a, b) => FrameNo(a).CompareTo(FrameNo(b)));
            return files;
        }

        static int FrameNo(string path)
        {
            string n = Path.GetFileNameWithoutExtension(path);
            int i = n.LastIndexOf('_');
            return int.TryParse(n.Substring(i + 1), out int v) ? v : 0;
        }

        static MediaEncoder NewEncoder(string path, int w, int h)
        {
            var h264 = new H264EncoderAttributes { gopSize = 30, numConsecutiveBFrames = 2, profile = VideoEncodingProfile.H264High };
            var vid = new VideoTrackEncoderAttributes(h264)
            {
                width = (uint)w, height = (uint)h, frameRate = new MediaRational(OutFps),
                includeAlpha = false, bitRateMode = VideoBitrateMode.High,
            };
            return new MediaEncoder(path, vid);
        }

        static Texture2D Load(string file)
        {
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            t.LoadImage(File.ReadAllBytes(file), false);
            return t;
        }

        /// <summary>録画した画像連番から、各方式の MP4 と左右に並べた 1920x1080 の MP4 を作る (ffmpeg 不要)。</summary>
        [MenuItem("Tools/Jump Demo/4. Build MP4 (no ffmpeg)")]
        public static void BuildVideos()
        {
            var phys = SortedFrames("Physics");
            var vel = SortedFrames("Velocity");
            if (phys.Length == 0 || vel.Length == 0)
            {
                Debug.LogWarning("[JumpDemo] 画像連番がありません。先に Record Both を実行してください。");
                return;
            }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var first = Load(phys[0]);
            int w = first.width, h = first.height;
            UnityEngine.Object.DestroyImmediate(first);
            if (w != VideoW || h != VideoH) Debug.LogWarning($"[JumpDemo] フレームが {w}x{h} です (想定 {VideoW}x{VideoH})。");

            // 1. 各方式の MP4
            foreach (var (name, frames) in new[] { ("Physics", phys), ("Velocity", vel) })
            {
                {
                    var rgba = new Texture2D(w, h, TextureFormat.RGBA32, false);   // エンコーダーは RGBA32 を要求する
                    using (var enc = NewEncoder(Path.Combine(DemoDir, $"demo_{name}.mp4"), w, h))
                        for (int i = 0, k = 0; i < frames.Length; i += FrameStep, k++)
                        {
                            var t = Load(frames[i]);
                            rgba.SetPixels32(t.GetPixels32());
                            enc.AddFrame(rgba, new MediaTime((long)k, (uint)OutFps));
                            UnityEngine.Object.DestroyImmediate(t);
                        }
                    UnityEngine.Object.DestroyImmediate(rgba);
                }
            }

            // 2. 左(物理演算) と 右(速度制御) を並べた MP4。短いほうは最後のフレームで止める
            int n = Math.Max(phys.Length, vel.Length);
            var canvas = new Texture2D(w * 2, h, TextureFormat.RGBA32, false);
            using (var enc = NewEncoder(Path.Combine(DemoDir, "jump_comparison_1920x1080.mp4"), w * 2, h))
                for (int i = 0, k = 0; i < n; i += FrameStep, k++)
                {
                    var a = Load(phys[Math.Min(i, phys.Length - 1)]);
                    var b = Load(vel[Math.Min(i, vel.Length - 1)]);
                    canvas.SetPixels32(0, 0, w, h, a.GetPixels32());
                    canvas.SetPixels32(w, 0, w, h, b.GetPixels32());
                    enc.AddFrame(canvas, new MediaTime((long)k, (uint)OutFps));
                    UnityEngine.Object.DestroyImmediate(a);
                    UnityEngine.Object.DestroyImmediate(b);
                }
            UnityEngine.Object.DestroyImmediate(canvas);

            Debug.Log($"[JumpDemo] MP4 を作成しました ({sw.Elapsed.TotalSeconds:F0}秒, 物理 {phys.Length} / 速度 {vel.Length} フレーム) -> {DemoDir}");
            if (!SessionState.GetBool(KeepFramesKey, false))
            {
                foreach (var m in new[] { "Physics", "Velocity" })
                    if (Directory.Exists(FramesDir(m))) Directory.Delete(FramesDir(m), true);
            }
        }
    }
}
