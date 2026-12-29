using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace PipeLab.Integration.EditorTools
{
    /// <summary>
    /// Plays SampleScene against a live backend, makes a few edits, and saves screenshots plus a report.
    /// Batch mode: set PIPELAB_API_URL and PIPELAB_SMOKE_OUT, then run with
    /// -executeMethod PipeLab.Integration.EditorTools.PipeLabPlaySmoke.RunBatch (without -quit or -nographics).
    /// </summary>
    public static class PipeLabPlaySmoke
    {
        private const string ActiveKey = "PipeLab.Smoke.Active";
        private static readonly List<string> Report = new List<string>();
        private static double startedAt;
        private static int step;
        private static int errors;
        private static string output;

        public static void RunBatch()
        {
            EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");
            SessionState.SetBool(ActiveKey, true);
            EditorApplication.EnterPlaymode();
        }

        // Entering Play mode reloads scripts, so the run is picked up again from here.
        [InitializeOnLoadMethod]
        private static void Resume()
        {
            if (!SessionState.GetBool(ActiveKey, false)) return;
            output = Environment.GetEnvironmentVariable("PIPELAB_SMOKE_OUT");
            if (string.IsNullOrEmpty(output)) output = Path.GetTempPath();
            Application.logMessageReceived += OnLog;
            EditorApplication.update += Tick;
        }

        private static void OnLog(string message, string stack, LogType type)
        {
            if (type == LogType.Log) return;
            if (type != LogType.Warning) errors++;
            if (Report.Count < 200) Report.Add(type + ": " + message + (type == LogType.Warning ? "" : "\n" + stack));
        }

        private static void Tick()
        {
            if (!EditorApplication.isPlaying) return;
            if (startedAt == 0d) startedAt = EditorApplication.timeSinceStartup;
            double time = EditorApplication.timeSinceStartup - startedAt;
            try
            {
                var client = UnityEngine.Object.FindObjectOfType<PipeLabProjectClient>();
                var renderer = UnityEngine.Object.FindObjectOfType<PipeLabProjectRenderer>();
                if (Environment.GetEnvironmentVariable("PIPELAB_SMOKE_DROP") == "1") DropTick(client, renderer, time);
                else if (Environment.GetEnvironmentVariable("PIPELAB_SMOKE_BURST") == "1") BurstTick(client, renderer, time);
                else if (Environment.GetEnvironmentVariable("PIPELAB_SMOKE_PLACE") == "1") PlaceTick(renderer, time);
                else if (step == 0 && time > 10d)
                {
                    step++;
                    Note("client: " + (client == null ? "MISSING" : client.Status + " | live=" + client.LiveState));
                    PipeLabProjectSnapshot project = client != null ? client.CurrentProject : null;
                    Note("project: " + (project == null ? "NONE" : project.name + " parts=" + project.components.Length +
                        " connections=" + project.connections.Length));
                    if (project != null && renderer != null)
                        foreach (PipeLabComponentDto part in project.components)
                            Note("view " + part.type + ": " + (renderer.TryGetView(part.id, out GameObject view)
                                ? "ok triangles=" + Triangles(view.transform) : "MISSING"));
                    Capture("1-loaded", 0f, 0f);
                    client?.RunSimulation();
                }
                else if (step == 1 && time > 15d)
                {
                    step++;
                    Note("simulation active: " + client.SimulationActive + " | " + client.DiagnosticMessage);
                    renderer.Select(Find(client, "valve"));
                }
                else if (step == 2 && time > 17d)
                {
                    step++;
                    Capture("2-simulating-selected", 0f, 0f);
                    Capture("3-left", -45f, 0f);
                    Capture("4-right", 45f, 0f);
                    Capture("5-down", 0f, 30f);
                    CaptureTable("6-table", renderer);
                    CaptureWithoutShadows(renderer);
                    PipeLabGraphics.SetTier(PipeLabGraphics.QualityTier.Headset);
                }
                else if (step == 3 && time > 19d)
                {
                    step++;
                    Capture("10-headset-flow", 0f, 0f);
                    CaptureTable("11-headset-table", renderer);
                    PipeLabGraphics.SetTier(PipeLabGraphics.QualityTier.Desktop);
                }
                else if (step == 4 && time > 20d) TurnCamera();
                else if (step == 5 && time > 21d)
                {
                    step++;
                    client.ToggleValve(Find(client, "valve"));
                    client.CreateComponent("tap", "Smoke tap", new[] { 1f, 0.2f, 3f });
                    client.UpdateComponentTransform(Find(client, "tank"), new[] { -4f, 0f, -2f }, 0.5f, new[] { 0f, 0.5f, 0f });
                }
                else if (step == 6 && time > 26d)
                {
                    step++;
                    PipeLabComponentDto valve = client.FindComponent(Find(client, "valve"));
                    Note("after edits: valve open=" + valve.open + " parts=" + client.CurrentProject.components.Length +
                        " | " + client.Status);
                    Note("scene triangles: " + SceneTriangles());
                    CaptureTable("7-edited", renderer);
                    renderer.Select(Find(client, "tank"));
                    StartTiming();
                }
                else if (step == 7 && time > 34d)
                {
                    step++;
                    Capture("8-tank-selected", 0f, 0f);
                    // Changes made on a website during the run should be visible here.
                    PipeLabComponentDto last = client.FindComponent(Find(client, "valve"));
                    Note("at the end: pressure=" + client.CurrentProject.source_pressure + " valve open=" + last.open + " valve flow=" + last.flow +
                        " live=" + client.LiveState + " simulation=" + client.SimulationActive);
                    Note("desktop graphics: " + AverageFps());
                    PipeLabGraphics.SetTier(PipeLabGraphics.QualityTier.Headset);
                    StartTiming();
                }
                else if (step == 8 && time > 41d)
                {
                    step++;
                    Note("headset graphics: " + AverageFps());
                    Capture("9-headset-graphics", 0f, 0f);
                    Finish();
                }
            }
            catch (Exception exception)
            {
                Note("SMOKE EXCEPTION at step " + step + ": " + exception);
                errors++;
                Finish();
            }
        }

        // Lets go of a part a little beside a bare corner, as a hand would, and checks what was built and saved.
        private static void DropTick(PipeLabProjectClient client, PipeLabProjectRenderer renderer, double time)
        {
            if (step == 0 && time > 9d)
            {
                step++;
                client.RunSimulation();
            }
            else if (step == 1 && time > 12d)
            {
                step++;
                NoteJoints("before", client);
                CaptureTable("drop-1-before", renderer);
                string valve = Find(client, "valve");
                PipeLabComponentDto dto = client.FindComponent(valve);
                var pose = new Pose(PipeLabCoordinates.ToUnity(dto.position) + new Vector3(0.12f, 0f, 0.25f),
                    PipeLabCoordinates.ToUnityRotation(dto.rotation, dto.rotation3));
                PipeLabDrop drop = PipeLabDropPlanner.Drop(client.CurrentProject, valve, pose);
                Note("drop: snapped=" + drop.snapped + " elbows=" + drop.elbows.Count + " moved=" + drop.moved.Count);
                client.ApplyDrop(valve, drop);
            }
            else if (step == 2 && time > 17d)
            {
                step++;
                NoteJoints("after", client);
                CaptureTable("drop-2-after", renderer);
                Finish();
            }
        }

        // Overloads the network until something bursts, then lowers the pressure again: it has to stay burst.
        private static double burstAt;

        // A headset that starts at floor level and finds the real head height later, then both buttons, pressed with a
        // ray that slips off before it is released.
        private static void PlaceTick(PipeLabProjectRenderer renderer, double time)
        {
            Transform space = Camera.main.transform.parent;
            if (step == 0 && time > 8d)
            {
                step++;
                NotePlace("start", renderer);
                space.position += Vector3.up * 1.6f;
            }
            else if (step == 1 && time > 8.2d) { step++; NotePlace("head moved up 1.6 m", renderer); }
            else if (step == 2 && time > 10d)
            {
                step++;
                NotePlace("a moment later", renderer);
                CaptureTable("place-1-table", renderer);
                Capture("place-2-view", 0f, 0f);
                space.RotateAround(Camera.main.transform.position, Vector3.up, 90f);
            }
            else if (step == 3 && time > 11d)
            {
                step++;
                NotePlace("turned 90 degrees", renderer);
                Slip("Recentre");
            }
            else if (step == 4 && time > 12d)
            {
                step++;
                NotePlace("Recentre pressed", renderer);
                Slip("Follow button");
            }
            else if (step == 5 && time > 13d)
            {
                step++;
                space.RotateAround(Camera.main.transform.position, Vector3.up, -70f);
                space.position += space.forward * 0.3f;
            }
            else if (step == 6 && time > 17d)
            {
                step++;
                NotePlace("Follow me, turned 70 degrees and walked", renderer);
                Capture("place-3-followed", 0f, 0f);
                Finish();
            }
        }

        private static void NotePlace(string when, PipeLabProjectRenderer renderer)
        {
            var bounds = new Bounds();
            bool any = false;
            foreach (Collider part in renderer.ContentRoot.GetComponentsInChildren<Collider>())
            {
                if (part.GetComponentInParent<PipeLabTableHandle>() != null) continue;
                if (any) bounds.Encapsulate(part.bounds); else { bounds = part.bounds; any = true; }
            }
            Transform head = Camera.main.transform;
            string Seen(Vector3 point)
            {
                Vector3 way = point - head.position;
                Vector3 flat = Vector3.ProjectOnPlane(way, Vector3.up);
                return Vector3.SignedAngle(Vector3.ProjectOnPlane(head.forward, Vector3.up), flat, Vector3.up).ToString("0") + " deg, " +
                    flat.magnitude.ToString("0.00") + " m away, " + way.y.ToString("0.00") + " m above the eyes";
            }
            GameObject controls = GameObject.Find("PipeLab control panel"), palette = GameObject.Find("PipeLab parts palette");
            Note(when + ": network " + Seen(bounds.center) + " | controls " + Seen(controls.transform.position) + " | parts " + Seen(palette.transform.position));
        }

        private static void Slip(string name)
        {
            foreach (PipeLabButton button in UnityEngine.Object.FindObjectsOfType<PipeLabButton>())
            {
                if (button.name != name) continue;
                var press = new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current);
                button.OnPointerDown(press);
                button.OnPointerUp(press);
                return;
            }
            Note("no button called " + name);
        }

        private static void BurstTick(PipeLabProjectClient client, PipeLabProjectRenderer renderer, double time)
        {
            if (step == 0 && time > 9d)
            {
                step++;
                client.SetSourcePressure(40f);
                client.RunSimulation();
            }
            else if (step == 1 && time > 14d)
            {
                step++;
                NoteBurst("at 40", client);
                CaptureTable("burst-1-before", renderer);
                client.SetSourcePressure(120f);
                client.RunSimulation();
            }
            else if (step == 2 && (BurstPart(client) != null || time > 24d))
            {
                step++;
                burstAt = time;
                NoteBurst("at 120", client);
            }
            else if (step == 3 && time > burstAt + 0.4d)
            {
                step++;
                CaptureTable("burst-2-flying", renderer);
                CapturePart("burst-3-flying-close", renderer, BurstPart(client));
            }
            else if (step == 4 && time > burstAt + 4d)
            {
                step++;
                CaptureTable("burst-4-landed", renderer);
                CapturePart("burst-5-landed-close", renderer, BurstPart(client));
                NoteBurst("at 120, later", client);
                client.SetSourcePressure(40f);
                client.RunSimulation();
            }
            else if (step == 5 && time > burstAt + 9d)
            {
                step++;
                NoteBurst("back at 40 (must still be burst)", client);
                CaptureTable("burst-6-lowered", renderer);
                Finish();
            }
        }

        private static string BurstPart(PipeLabProjectClient client)
        {
            foreach (PipeLabComponentDto part in client.CurrentProject.components) if (part.burst) return part.id;
            return null;
        }

        private static void NoteBurst(string when, PipeLabProjectClient client)
        {
            var burst = new List<string>();
            var wet = new List<string>();
            foreach (PipeLabComponentDto part in client.CurrentProject.components)
            {
                if (part.burst) burst.Add(part.name + " (" + part.id + ")");
                if (part.flow > 0f) wet.Add(part.name);
            }
            Note(when + ": pressure=" + client.CurrentProject.source_pressure + " burst=[" + string.Join(", ", burst) + "] with water=[" +
                string.Join(", ", wet) + "] | " + client.DiagnosticMessage);
        }

        private static void CapturePart(string name, PipeLabProjectRenderer renderer, string id)
        {
            if (!renderer.TryGetView(id, out GameObject view)) { Note(name + ": nothing to capture"); return; }
            Vector3 offset = new Vector3(0.5f, 0.8f, -1f).normalized * (2.2f * renderer.WorldScale);
            Render(name, view.transform.position + offset, Quaternion.LookRotation(-offset), 50f);
        }

        private static void NoteJoints(string when, PipeLabProjectClient client)
        {
            int sealedJoints = 0, wet = 0;
            foreach (PipeLabConnectionDto joint in client.CurrentProject.connections)
                if (PipeLabJoints.IsSealed(client.CurrentProject, joint)) sealedJoints++;
            foreach (PipeLabComponentDto part in client.CurrentProject.components) if (part.flow > 0f) wet++;
            Note(when + ": parts=" + client.CurrentProject.components.Length + " joints=" + client.CurrentProject.connections.Length +
                " sealed=" + sealedJoints + " parts with water=" + wet + " | " + client.DiagnosticMessage + " | " + client.Status);
        }

        private static int timedFrames;
        private static float timedFrom;

        private static void StartTiming()
        {
            timedFrames = Time.frameCount;
            timedFrom = Time.realtimeSinceStartup;
        }

        private static string AverageFps() =>
            ((Time.frameCount - timedFrames) / (Time.realtimeSinceStartup - timedFrom)).ToString("0") + " fps on average";

        // Turns the camera a little every frame, then saves the last real frame: blur needs movement between frames.
        private static RenderTexture turning;
        private static int turns, lastTurnFrame;
        private static Quaternion beforeTurning;

        private static void TurnCamera()
        {
            Camera camera = Camera.main;
            if (turning == null)
            {
                turning = new RenderTexture(1600, 900, 24) { antiAliasing = 4 };
                beforeTurning = camera.transform.rotation;
                camera.targetTexture = turning;
            }
            if (Time.frameCount == lastTurnFrame) return;
            lastTurnFrame = Time.frameCount;
            if (turns++ < 12)
            {
                camera.transform.rotation = Quaternion.Euler(0f, turns * 1.5f - 9f, 0f) * beforeTurning;
                return;
            }
            var image = new Texture2D(1600, 900, TextureFormat.RGB24, false);
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = turning;
            image.ReadPixels(new Rect(0, 0, 1600, 900), 0, 0);
            image.Apply();
            RenderTexture.active = previous;
            File.WriteAllBytes(Path.Combine(output, "12-turning.png"), image.EncodeToPNG());
            Note("turning capture: rotation now " + camera.transform.eulerAngles + ", blur on=" + PipeLabGraphics.MotionBlur);
            camera.targetTexture = null;
            camera.transform.rotation = beforeTurning;
            UnityEngine.Object.Destroy(image);
            UnityEngine.Object.Destroy(turning);
            step++;
        }

        private static void Finish()
        {
            EditorApplication.update -= Tick;
            SessionState.EraseBool(ActiveKey);
            Note("errors: " + errors);
            File.WriteAllLines(Path.Combine(output, "smoke-report.txt"), Report);
            if (Application.isBatchMode) EditorApplication.Exit(errors == 0 ? 0 : 1);
            else EditorApplication.ExitPlaymode();
        }

        private static void Note(string line) => Report.Add("# " + line);

        private static string Find(PipeLabProjectClient client, string type)
        {
            foreach (PipeLabComponentDto part in client.CurrentProject.components)
                if (part.type == type) return part.id;
            throw new InvalidOperationException("No part of type " + type);
        }

        private static void Capture(string name, float yaw, float pitch)
        {
            Transform head = Camera.main.transform;
            Render(name, head.position, head.rotation * Quaternion.Euler(pitch, yaw, 0f), 60f);
        }

        private static void CaptureTable(string name, PipeLabProjectRenderer renderer)
        {
            var bounds = new Bounds();
            bool any = false;
            foreach (Renderer item in renderer.ContentRoot.GetComponentsInChildren<Renderer>())
            {
                if (!item.enabled) continue;
                if (any) bounds.Encapsulate(item.bounds); else { bounds = item.bounds; any = true; }
            }
            Vector3 offset = new Vector3(0.35f, 0.75f, -1f).normalized * Mathf.Max(0.3f, bounds.size.magnitude * 1.05f);
            Render(name, bounds.center + offset, Quaternion.LookRotation(-offset), 50f);
        }

        // Uses the app's own camera, because the image effect and the reflection belong to it.
        private static void Render(string name, Vector3 position, Quaternion rotation, float fieldOfView)
        {
            Camera camera = Camera.main;
            Transform eye = camera.transform;
            Vector3 oldPosition = eye.position;
            Quaternion oldRotation = eye.rotation;
            float oldField = camera.fieldOfView;
            RenderTexture oldTarget = camera.targetTexture;
            var target = new RenderTexture(1600, 900, 24) { antiAliasing = 4 };
            var image = new Texture2D(1600, 900, TextureFormat.RGB24, false);
            try
            {
                camera.targetTexture = target;
                camera.fieldOfView = fieldOfView;
                eye.SetPositionAndRotation(position, rotation);
                var stage = UnityEngine.Object.FindObjectOfType<PipeLabStage>();
                if (stage != null) stage.SendMessage("LateUpdate"); // redraws the reflection for this view
                camera.Render();
                RenderTexture previous = RenderTexture.active;
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, 1600, 900), 0, 0);
                image.Apply();
                RenderTexture.active = previous;
                File.WriteAllBytes(Path.Combine(output, name + ".png"), image.EncodeToPNG());
            }
            finally
            {
                camera.targetTexture = oldTarget;
                camera.fieldOfView = oldField;
                eye.SetPositionAndRotation(oldPosition, oldRotation);
                UnityEngine.Object.Destroy(image);
                UnityEngine.Object.Destroy(target);
            }
        }

        // The same view with shadows off, to compare with 6-table.
        private static void CaptureWithoutShadows(PipeLabProjectRenderer renderer)
        {
            Note("shadows: " + QualitySettings.shadows + " distance=" + QualitySettings.shadowDistance + " level=" +
                QualitySettings.names[QualitySettings.GetQualityLevel()] + " path=" + Camera.main.actualRenderingPath +
                " scale=" + renderer.ContentRoot.lossyScale.x);
            var lights = new List<Light>();
            foreach (Light light in UnityEngine.Object.FindObjectsOfType<Light>())
            {
                Note("light " + light.name + ": " + light.type + " " + light.shadows + " intensity=" + light.intensity +
                    " direction=" + light.transform.forward + " mode=" + light.renderMode + " mask=" + light.cullingMask);
                if (light.shadows != LightShadows.Soft) continue;
                light.shadows = LightShadows.None;
                lights.Add(light);
            }
            CaptureTable("6-table-no-shadows", renderer);
            foreach (Light light in lights) light.shadows = LightShadows.Soft;
        }

        private static long Triangles(Transform root)
        {
            long count = 0;
            foreach (MeshFilter filter in root.GetComponentsInChildren<MeshFilter>())
            {
                Mesh mesh = filter.sharedMesh;
                if (mesh == null) continue;
                for (int i = 0; i < mesh.subMeshCount; i++) count += mesh.GetIndexCount(i) / 3;
            }
            return count;
        }

        private static long SceneTriangles()
        {
            long count = 0;
            foreach (GameObject root in UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetRootGameObjects())
                count += Triangles(root.transform);
            return count;
        }
    }
}
