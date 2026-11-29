using System;
using System.Linq;
using System.Reflection;
using CampusCommons.GrandLibrary;
using CampusCommons.Webcam;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class BoardgameSeatVerification
{
 const string Key="BoardgameSeatVerification.Pending";
 static Player player; static LobbyStudyWebcam study; static Seat[] boards,studies,others; static int step,index; static double next;
 public static void Run(){EditorSceneManager.OpenScene("Assets/StudyImmersive/Scenes/GrandLibrary_Living.unity");SessionState.SetBool("CodexLocalQuizFixture",true);SessionState.SetBool(Key,true);EditorApplication.EnterPlaymode();}
 [InitializeOnLoadMethod] static void Resume(){EditorApplication.delayCall+=()=>{if(SessionState.GetBool(Key,false))EditorApplication.update+=Tick;};}
 static void Check(bool condition,string message){if(!condition)throw new Exception(message);}
 static bool InGroup(Seat s,string name){for(var t=s.transform;t;t=t.parent)if(t.name==name)return true;return false;}
 static void Sit(Seat seat){var body=player.GetComponent<CharacterController>();body.enabled=false;player.transform.position=seat.transform.position-Vector3.up*.6f;body.enabled=true;Check(player.TrySit(seat),"Cannot sit: "+seat.name);}
 static void Tick(){if(!EditorApplication.isPlaying || EditorApplication.isPaused || EditorApplication.timeSinceStartup<next)return;try {
  if(step==0){if(Time.timeSinceLevelLoad<3)return;player=UnityEngine.Object.FindAnyObjectByType<Player>();study=UnityEngine.Object.FindAnyObjectByType<LobbyStudyWebcam>();Check(player && study && player.isActiveAndEnabled,"Player or webcam missing");var all=UnityEngine.Object.FindObjectsByType<Seat>(FindObjectsSortMode.None);boards=all.Where(s=>InGroup(s,"Boardgame seating")).ToArray();studies=all.Where(s=>s.GetComponentInParent<StudySeatGroup>()).ToArray();others=all.Where(s=>InGroup(s,"Lounge Seating")).ToArray();Check(boards.Length==18 && studies.Length==24 && others.Length==20,"Wrong seat counts: "+boards.Length+"/"+studies.Length+"/"+others.Length);study.SendMessage("OnApplicationFocus",true);Sit(boards[0]);step=1;next=EditorApplication.timeSinceStartup+.16;}
  else if(step==1 || step==2){var list=step==1?boards:others;Check(list[index].occupant==player,"Non-study sitting lost");Check(!study.IsAvailable && !study.IsRunning && !study.PreviewReady,"Non-study seat opened study");var f=typeof(LobbyStudyWebcam).GetField("previewAttempted",BindingFlags.Instance|BindingFlags.NonPublic);Check(f!=null && !(bool)f.GetValue(study),"Non-study seat attempted camera");player.Stand();Check(!list[index].occupant,"Stand did not release seat");index++;if(index<list.Length){Sit(list[index]);next=EditorApplication.timeSinceStartup+.16;}else{index=0;if(step==1){Sit(others[0]);step=2;}else{study.SendMessage("OnApplicationFocus",false);Sit(studies[0]);step=3;}next=EditorApplication.timeSinceStartup+.16;}}
  else if(step==3){Check(studies[index].occupant==player && study.IsAvailable && !study.IsRunning,"Study chair not recognized: "+studies[index].name);study.EndStudy();Check(!studies[index].occupant,"Study exit did not release seat");index++;if(index<studies.Length){Sit(studies[index]);next=EditorApplication.timeSinceStartup+.16;}else{step=4;next=EditorApplication.timeSinceStartup+.2;}}
  else {Check(!study.IsAvailable && !study.IsRunning,"Study available after standing");Debug.Log("BOARDGAME_SEAT_PLAY_PASS: 18 boardgame and 20 lounge seats no webcam request; 24 study seats recognized and released; camera disabled during study-seat checks");Finish(0);}
 }catch(Exception e){Debug.LogException(e);Finish(1);}}
 static void Finish(int code){EditorApplication.update-=Tick;SessionState.SetBool(Key,false);EditorApplication.Exit(code);}
}
