using System;
using System.Collections.Generic;
using System.Reflection;
using CampusCommons.GrandLibrary;
using CampusCommons.LibraryCharacter;
using CampusCommons.StudyImmersive;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class EscapeAlternatePursuitVerification
{
    const string Key = "EscapeAlternatePursuitVerification";
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static object Get(object o, string n) => o.GetType().GetField(n, Flags).GetValue(o);
    static void Set(object o, string n, object v) => o.GetType().GetField(n, Flags).SetValue(o, v);
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    static void Place(CharacterController c, Vector3 p) { c.enabled = false; c.transform.position = p; c.enabled = true; Physics.SyncTransforms(); }
    static Door DoorAt(float x)
    {
        var go = new GameObject("Alternate route test door");
        go.SetActive(false); go.transform.position = new Vector3(x, 0, 1000.75f);
        var panel = go.AddComponent<BoxCollider>(); panel.center = Vector3.up; panel.size = new Vector3(.45f, 2, .1f);
        var door = go.AddComponent<Door>(); door.hinge = go.transform; go.SetActive(true); return door;
    }
    public static void Run() { EditorSceneManager.OpenScene("Assets/StudyImmersive/Scenes/GrandLibrary_Living.unity"); SessionState.SetBool("CodexLocalQuizFixture", true); SessionState.SetBool(Key, true); EditorApplication.EnterPlaymode(); }
    [InitializeOnLoadMethod] static void Init() { EditorApplication.delayCall += () => { if (SessionState.GetBool(Key, false)) EditorApplication.update += Tick; }; }
    static void Tick()
    {
        if (!EditorApplication.isPlaying || Time.timeSinceLevelLoad < 2) return;
        SessionState.SetBool(Key, false); EditorApplication.update -= Tick;
        try
        {
            var game = UnityEngine.Object.FindAnyObjectByType<EscapeGame>();
            var player = UnityEngine.Object.FindAnyObjectByType<Player>();
            Check(game.BeginSelection(player) && game.ChooseMode(EscapeGame.Mode.Easy), "Could not start round");
            var world = game.World; world.enabled = false;
            var professor = Get(world, "professor"); var professorBody = (CharacterController)Get(professor, "body");
            var worker = (GameObject)Get(Get(world, "worker"), "root"); worker.SetActive(false);
            var monster = game.monster; monster.enabled = false;
            var cleaner = (EscapeCorridorCleaner)Get(world, "cleaner"); if (cleaner) cleaner.gameObject.SetActive(false);
            var first = DoorAt(1000); var second = DoorAt(1002); var doors = new[] { first, second };
            Set(world, "doors", doors); Set(monster, "doors", doors);
            var grid = ScriptableObject.CreateInstance<SchoolGrid>(); grid.step = .5f; grid.minX = 1998; grid.minZ = 1998; grid.width = 9; grid.height = 9; grid.links = new byte[81];
            for (int z = 0; z < 9; z++) for (int x = 0; x < 9; x++) grid.links[z * 9 + x] = (byte)((z < 8 ? 1 : 0) | (x < 8 ? 2 : 0) | (z > 0 ? 4 : 0) | (x > 0 ? 8 : 0));
            for (int x = 0; x < 9; x++) if (x != 2 && x != 6) { grid.links[3 * 9 + x] &= unchecked((byte)~1); grid.links[4 * 9 + x] &= unchecked((byte)~4); }
            Set(world, "map", grid); monster.map = grid;
            Vector3 start = new Vector3(1001, .08f, 999.5f), target = new Vector3(1001, .08f, 1002);
            Place(player.GetComponent<CharacterController>(), target); Place(professorBody, start);
            Check(first.TryLock(15f, null) && second.TryLock(15f, null), "Could not lock both routes");
            var canSeeProfessor = typeof(EscapeWorld).GetMethod("CanSeePlayer", Flags);
            Check((bool)canSeeProfessor.Invoke(world, new object[] { 12f }), "Professor has no line of sight");
            var updateProfessor = typeof(EscapeWorld).GetMethod("UpdatePatrols", Flags);
            updateProfessor.Invoke(world, new object[] { .1f });
            var blocked = (Door)Get(professor, "blockedPursuitDoor");
            Check(blocked && !(bool)Get(professor, "pursuing"), "Professor did not give up unreachable player");
            for (int i = 0; i < 12; i++) { Place(professorBody, start); updateProfessor.Invoke(world, new object[] { .1f }); }
            Check((Door)Get(professor, "blockedPursuitDoor") == blocked && !(bool)Get(professor, "pursuing"), "Professor kept chasing when both routes locked");
            var alternate = blocked == first ? second : first; alternate.Unlock();
            for (int i = 0; i < 12 && !(bool)Get(professor, "pursuing"); i++) { Place(professorBody, start); updateProfessor.Invoke(world, new object[] { .1f }); }
            Check(blocked.IsLocked && (bool)Get(professor, "pursuing"), "Professor failed to resume with original door still locked");
            var professorRoute = (List<Vector3>)Get(professor, "route"); Check(professorRoute.Count > 0, "Professor has no alternate route");
            Vector3 previous = professorBody.transform.position; foreach (var point in professorRoute) { Check(!world.IsEdgeBlocked(previous, point), "Professor route crosses locked door"); previous = point; }
            Debug.Log("PROFESSOR_ALTERNATE_PURSUIT_RESUMED originalDoorLocked=true");
            first.Unlock(); second.Unlock(); Check(first.TryLock(15f, null) && second.TryLock(15f, null), "Could not relock routes");
            Place(professorBody, new Vector3(1010, .08f, 1010)); Place(monster.GetComponent<CharacterController>(), start);
            monster.SpeedUp(); Set(monster, "wakeRemaining", 0f); Set(monster, "goal", target); Set(monster, "hasGoal", true); Set(monster, "repathRemaining", 0f);
            typeof(Monster).GetMethod("UpdatePathPlan", Flags).Invoke(monster, new object[] { .1f });
            var monsterBlocked = (Door)Get(monster, "blockedChaseDoor"); Check(monsterBlocked && monster.State == Monster.Behaviour.Patrol, "Monster did not abandon blocked chase");
            var sight = typeof(Monster).GetMethod("CanSeeTarget", Flags); Check((bool)sight.Invoke(monster, null), "Monster has no line of sight");
            var updateMonster = typeof(Monster).GetMethod("UpdateVisibilityAndChase", Flags);
            for (int i = 0; i < 12; i++) updateMonster.Invoke(monster, new object[] { .1f });
            Check((Door)Get(monster, "blockedChaseDoor") == monsterBlocked && monster.State == Monster.Behaviour.Patrol, "Monster chased despite both doors locked");
            (monsterBlocked == first ? second : first).Unlock();
            for (int i = 0; i < 12 && monster.State != Monster.Behaviour.Chase; i++) updateMonster.Invoke(monster, new object[] { .1f });
            Check(monsterBlocked.IsLocked && monster.State == Monster.Behaviour.Chase, "Monster failed to resume with original door locked");
            Set(monster, "repathRemaining", 0f); typeof(Monster).GetMethod("UpdatePathPlan", Flags).Invoke(monster, new object[] { .1f });
            var route = (List<Vector3>)Get(monster, "path"); Check(route.Count > 0, "Monster has no alternate route");
            previous = monster.transform.position; foreach (var point in route) { Check(!world.IsEdgeBlocked(previous, point), "Monster route crosses locked door"); previous = point; }
            Debug.Log("MONSTER_ALTERNATE_PURSUIT_RESUMED originalDoorLocked=true"); game.ExitToLobby(); EditorApplication.Exit(0);
        }
        catch (Exception e) { Debug.LogException(e); EditorApplication.Exit(1); }
    }
}
