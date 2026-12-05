using UnityEngine.EventSystems;

namespace CampusCommons.LiarGame
{
    public class LiarGamePointerInputModule : StandaloneInputModule
    {
        public override bool ShouldActivateModule()
        {
            // 등록되지 않은 Submit, Cancel 등의 입력을 조회하지 않음
            // 마우스 기반 UI 테스트를 위해 모듈을 활성화
            return gameObject.activeInHierarchy && enabled;
        }

        public override void Process()
        {
            // 선택된 입력란에 텍스트 입력을 전달하고 마우스 이벤트를 처리합니다.
            SendUpdateEventToSelectedObject();
            ProcessMouseEvent();
        }
    }
}