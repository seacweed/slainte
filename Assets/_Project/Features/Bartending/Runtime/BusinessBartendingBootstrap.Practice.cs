namespace Slainte.Bartending
{
    // 에피소드 튜토리얼용 연습 제조. 손님 주문 없이 제조대만 열며, 쓴 술을 재고에서 빼지 않는다.
    // 대사를 띄운 채 조작해야 하므로, PracticeInputEnabled인 동안에는 "대화창이 열려 있으면 조작 금지" 규칙을 풀어 준다.
    public sealed partial class BusinessBartendingBootstrap
    {
        private bool practiceActive;
        private bool practiceServingEnabled;

        public BartendingItemAccess ItemAccess { get; } = new BartendingItemAccess();
        public bool PracticeInputEnabled { get; set; }

        // 서빙 차례가 아닐 때 손님 쪽에서 잔을 놓아 제출돼 버리면 세션이 닫힌 것처럼 굳으므로 단계별로 연다.
        public bool PracticeServingEnabled
        {
            get => practiceServingEnabled;
            set { practiceServingEnabled = value; ApplyPracticeRules(); }
        }

        public void BeginPractice()
        {
            practiceActive = true;
            ApplyPracticeRules();
        }

        // 제조 모드를 벗어난 뒤에 부른다. 먼저 부르면 정리 과정에서 연습에 쓴 술이 재고에서 빠진다.
        public void EndPractice()
        {
            practiceActive = false;
            PracticeInputEnabled = false;
            practiceServingEnabled = false;
            ApplyPracticeRules();
        }

        public bool IsPracticeItemPlaced(string id) => IsSessionReady && session.Supply.IsItemPlaced(id);
        public bool IsPracticeItemTilting => session != null && session.Rig != null && session.Rig.Interactor.Rotating;
        public float GetPracticeGlassVolume() => IsSessionReady ? session.GetLargestGlassVolume() : 0f;

        private void ApplyPracticeRules()
        {
            if (session == null || session.Supply == null) return;
            session.DispenserLocked = !ItemAccess.IsAllowed(BartendingItemAccess.DispenserId);
            session.Supply.ConsumesStock = !practiceActive;
            session.ServingEnabled = !practiceActive || practiceServingEnabled;
            session.RequiresFilledGlass = practiceActive;
        }
    }
}
