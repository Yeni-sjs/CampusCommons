using System;
using System.Linq;
using CampusCommons.Account;
using CampusCommons.GrandLibrary;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CampusCommons.LiarGame
{
    internal sealed class LiarGameMafiaRoom : MonoBehaviour
    {
        private const string LobbyScene = "Assets/StudyImmersive/Scenes/GrandLibrary_Living.unity";
        private static readonly Vector3 StagePosition = new Vector3(0, -250, 0);
        private static bool WorldReady => AccountGate.Instance && AccountGate.Instance.Ready;

        private Seat[] chairs;
        private Seat occupied;
        private Player player;
        private LiarGameScreen sessionPrefab;
        private LiarGameScreen session;
        private Transform sessionParent;
        private CursorLockMode previousCursorLock;
        private bool previousCursorVisible;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Install()
        {
            SceneManager.sceneLoaded -= AttachToLobby;
            SceneManager.sceneLoaded += AttachToLobby;
        }

        private static void AttachToLobby(Scene scene, LoadSceneMode mode)
        {
            if (scene.path != LobbyScene) return;
            var room = new GameObject("Mafia Room Liar Game");
            SceneManager.MoveGameObjectToScene(room, scene);
            room.AddComponent<LiarGameMafiaRoom>();
        }

        private void Awake()
        {
            chairs = FindObjectsByType<Seat>().Where(seat => seat.gameObject.scene == gameObject.scene
                && seat.name.StartsWith("Mafia Seat ", StringComparison.Ordinal)).ToArray();
            sessionPrefab = Resources.Load<LiarGameScreen>("LiarGame/MafiaSession");
            if (!sessionPrefab)
            {
                Debug.LogError("[LiarGame] 착석 게임 프리팹을 찾지 못했습니다.");
                enabled = false;
                return;
            }
            var parent = new GameObject("Mafia round presentation");
            parent.transform.SetParent(transform, false);
            parent.SetActive(false);
            sessionParent = parent.transform;
        }

        private void LateUpdate()
        {
            if (session)
            {
                if (!WorldReady || !player || !occupied || occupied.occupant != player
                    || player.currentSpace != Portal.Space.Mafia || Input.GetKeyDown(KeyCode.Escape))
                    CloseGame();
                return;
            }

            if (!WorldReady) return;
            foreach (var seat in chairs)
            {
                var occupant = seat ? seat.occupant : null;
                if (!occupant || !occupant.isActiveAndEnabled || occupant.IsExitConfirmOpen
                    || occupant.currentSpace != Portal.Space.Mafia) continue;

                OpenGame(seat);
                occupied = seat;
                player = occupant;
                previousCursorLock = Cursor.lockState;
                previousCursorVisible = Cursor.visible;
                player.enabled = false;
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
                return;
            }
        }

        private void OpenGame(Seat playerSeat)
        {
            // The seat anchor is a child of its chair, which belongs to the existing table set.
            Transform tableSet = playerSeat.transform.parent?.parent;
            Vector3 center = tableSet ? tableSet.position : StagePosition;
            Vector3 viewer = Vector3.ProjectOnPlane(playerSeat.transform.position - center, Vector3.up).normalized;
            Vector3 right = Vector3.Cross(Vector3.up, -viewer);
            Transform[] seats = chairs.Where(seat => seat && seat != playerSeat && !seat.occupant)
                .Select(seat => seat.transform)
                .Where(anchor => anchor.parent && anchor.parent.parent == tableSet)
                .OrderBy(anchor => Vector3.Dot(anchor.position - center, viewer))
                .Take(6)
                .OrderBy(anchor => Vector3.Dot(anchor.position - center, right))
                .ToArray();
            bool inRoom = tableSet && seats.Length == 6 && viewer.sqrMagnitude > .5f;
            Quaternion facing = inRoom ? Quaternion.LookRotation(-viewer) : Quaternion.identity;

            session = Instantiate(sessionPrefab, inRoom ? center : StagePosition, facing, sessionParent);
            if (inRoom) session.GetComponent<LiarGame3DStage>().UseRoomSeats(seats);
            sessionParent.gameObject.SetActive(true);
            session.BindSeatExit(CloseGame);
        }

        private void CloseGame()
        {
            sessionParent.gameObject.SetActive(false);
            session.gameObject.SetActive(false);
            Destroy(session.gameObject);
            session = null;

            bool canResume = WorldReady;
            if (player && occupied && occupied.occupant == player)
            {
                player.Stand();
                if (!canResume && player.TryGetComponent<CharacterController>(out var body))
                    body.enabled = false;
            }
            if (player && canResume)
            {
                player.enabled = true;
                Cursor.lockState = previousCursorLock;
                Cursor.visible = previousCursorVisible;
            }
            occupied = null;
            player = null;
        }
    }
}
