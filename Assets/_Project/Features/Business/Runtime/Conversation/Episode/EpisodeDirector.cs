using System.Collections;
using System.Collections.Generic;
using Slainte.Bartending;
using UnityEngine;

// 노드의 연출 명령(EpisodeDirective)을 실제 기능에 연결한다. 화면 표시는 EpisodeStagePresenter, 아이템 잠금은
// BartendingItemAccess, 제조대는 BusinessBartendingBootstrap의 연습 모드에 위임하고, 여기서는 실행 시점과 복구만 맡는다.
// 연습 제조: 손님 주문·판정·대금 없이 제조대만 연다. 진행 조건 노드에서 열리고, 이어지는 대사 노드 동안에도
// 제조대에 놓인 물건을 유지하다가 서빙·암전·선택지·실제 제조·에피소드 종료에서 닫힌다.
// 잠금·연출은 다음 명령이 바꿀 때까지 유지되고, 에피소드가 끝나거나 중단되면 ResetAll이 모두 되돌린다.
public class EpisodeDirector : MonoBehaviour
{
    // 제조대가 끝내 열리지 않으면 클릭 진행으로 바꿔 영업이 멈추지 않게 한다.
    private const float PracticePrepareTimeout = 10f;
    // 놓자마자 떨어지거나 다시 집는 순간을 완료로 치지 않는다.
    private const float PlacedStableSeconds = 0.4f;
    // 용량 조회는 입자 전체를 훑으므로 매 프레임 하지 않는다.
    private const float PourCheckInterval = 0.2f;

    [SerializeField] private EpisodeStagePresenter stage;
    [SerializeField] private GameModeManager modeManager;
    [SerializeField] private RecipeBookUI recipeBook;
    [SerializeField] private OrderTicketUI orderTicketUI;
    [SerializeField] private IngredientSelectionUI ingredientSelection;

    private BusinessBartendingBootstrap _bartending;
    private EpisodeDirective _wait;
    private bool _waitMet;
    private float _pourTargetMl;
    private float _placedSince;
    private float _nextPourCheck;

    public EpisodeStagePresenter Stage => stage;
    public bool IsPracticing { get; private set; }
    public bool IsWaitReady { get; private set; }

    private void Awake()
    {
        if (stage != null && stage.Prop != null)
            stage.Prop.Clicked += HandlePropClicked;
    }

    private void OnDestroy()
    {
        if (stage != null && stage.Prop != null)
            stage.Prop.Clicked -= HandlePropClicked;
        if (_bartending != null)
            _bartending.CompositionServeRequested -= HandleServed;
    }

    // 노드에 들어올 때 유지형 상태(잠금·배경·소품)를 바꾼다. 오버레이와 진행 조건은 러너가 대사와 순서를 맞춰 따로 부른다.
    public void ApplyState(EpisodeNode node)
    {
        List<EpisodeDirective> directives = node.directives;
        for (int i = 0; directives != null && i < directives.Count; i++)
        {
            EpisodeDirective directive = directives[i];
            switch (directive.type)
            {
                case EpisodeDirectiveType.AllowItems:
                    ResolveBartending()?.ItemAccess.SetAllowed(EpisodeDirectiveRules.SplitList(directive.value));
                    break;
                case EpisodeDirectiveType.LockGuides:
                    SetGuidesLocked(EpisodeDirectiveRules.ParseSwitch(directive.value));
                    break;
                case EpisodeDirectiveType.Background:
                    stage?.SetBackground(directive.value);
                    break;
                case EpisodeDirectiveType.ShowProp:
                    stage?.SetProp(directive.value);
                    break;
            }
        }
    }

    // 진행 조건을 준비한다. 제조대가 필요한 조건은 제조 모드가 열릴 때까지 기다리며, 실패하면 IsWaitReady가 false로 남는다.
    public IEnumerator PrepareWait(EpisodeDirective wait)
    {
        CancelWait();
        if (!EpisodeDirectiveRules.IsPracticeWait(wait.type))
        {
            // 화면에 없는 소품을 기다리면 영영 진행할 수 없다.
            IsWaitReady = stage != null && stage.Prop != null
                && string.Equals(stage.Prop.Key, wait.value, System.StringComparison.OrdinalIgnoreCase);
            if (IsWaitReady) BeginWait(wait);
            else Debug.LogError($"[EpisodeDirector] 클릭할 소품이 화면에 없어 클릭 진행으로 바꿉니다: {wait.value}");
            yield break;
        }

        BusinessBartendingBootstrap bartending = ResolveBartending();
        if (bartending == null || modeManager == null)
        {
            Debug.LogError("[EpisodeDirector] 제조 기능을 찾지 못해 클릭 진행으로 바꿉니다.");
            yield break;
        }

        if (!IsPracticing)
        {
            IsPracticing = true;
            bartending.BeginPractice();
            modeManager.RequestModeChange(GameMode.CraftingMode);
        }
        bartending.PracticeInputEnabled = true;

        float elapsed = 0f;
        while (!bartending.IsSessionReady && elapsed < PracticePrepareTimeout)
        {
            elapsed += Time.deltaTime;
            yield return null;
            // 기다리는 사이 에피소드가 강제 종료되면 정리된 상태를 다시 켜지 않는다.
            if (!IsPracticing) yield break;
        }

        if (!bartending.IsSessionReady)
        {
            Debug.LogError("[EpisodeDirector] 제조대가 준비되지 않아 클릭 진행으로 바꿉니다.");
            EndPractice();
            yield break;
        }

        BeginWait(wait);
        IsWaitReady = true;
    }

    // 매 프레임 불린다. 놓기·따르기는 상태를 살피고, 서빙·클릭은 이벤트가 _waitMet을 켠다.
    public bool IsWaitComplete()
    {
        if (_wait == null || _waitMet)
            return _waitMet;

        switch (_wait.type)
        {
            case EpisodeDirectiveType.WaitPlace:
                if (!_bartending.IsPracticeItemPlaced(_wait.value))
                    _placedSince = -1f;
                else if (_placedSince < 0f)
                    _placedSince = Time.time;
                else
                    _waitMet = Time.time - _placedSince >= PlacedStableSeconds;
                break;
            case EpisodeDirectiveType.WaitPour:
                // 기울이는 도중에 끊으면 병을 세우기 전에 조작이 멈추므로, 우클릭을 놓은 뒤에 완료한다.
                if (Time.time >= _nextPourCheck && !_bartending.IsPracticeItemTilting)
                {
                    _nextPourCheck = Time.time + PourCheckInterval;
                    _waitMet = _bartending.GetPracticeGlassVolume() >= _pourTargetMl;
                }
                break;
        }
        return _waitMet;
    }

    // 조건이 끝나면 조작만 막고 제조대는 남긴다. 서빙은 연습의 끝이므로 제조대까지 닫는다.
    public void FinishWait()
    {
        bool served = _wait != null && _wait.type == EpisodeDirectiveType.WaitServe;
        CancelWait();
        if (served)
            EndPractice();
    }

    public void EndPractice()
    {
        if (!IsPracticing)
            return;
        IsPracticing = false;
        // 모드를 먼저 바꿔 제조대를 닫아야, 연습에서 쓴 술이 재고에서 빠지지 않는 상태로 정리된다.
        modeManager?.RequestModeChange(GameMode.EpisodeMode);
        _bartending?.EndPractice();
    }

    public void ResetAll()
    {
        CancelWait();
        EndPractice();
        _bartending?.ItemAccess.Clear();
        SetGuidesLocked(false);
        stage?.ResetStage();
    }

    private void BeginWait(EpisodeDirective wait)
    {
        _wait = wait;
        _placedSince = -1f;
        _nextPourCheck = 0f;
        if (wait.type == EpisodeDirectiveType.WaitPour)
            EpisodeDirectiveRules.TryParseAmount(wait.value, out _pourTargetMl);
        if (_bartending != null)
            _bartending.PracticeServingEnabled = wait.type == EpisodeDirectiveType.WaitServe;
        if (wait.type == EpisodeDirectiveType.WaitPlace)
            ingredientSelection?.ShowCategoryOf(wait.value);
    }

    private void CancelWait()
    {
        _wait = null;
        _waitMet = false;
        IsWaitReady = false;
        if (_bartending != null)
        {
            _bartending.PracticeInputEnabled = false;
            _bartending.PracticeServingEnabled = false;
        }
    }

    private void HandleServed(CocktailComposition composition)
    {
        if (_wait != null && _wait.type == EpisodeDirectiveType.WaitServe)
            _waitMet = true;
    }

    private void HandlePropClicked(string key)
    {
        if (_wait != null && _wait.type == EpisodeDirectiveType.WaitClick
            && string.Equals(key, _wait.value, System.StringComparison.OrdinalIgnoreCase))
            _waitMet = true;
    }

    private void SetGuidesLocked(bool locked)
    {
        recipeBook?.SetLocked(locked);
        orderTicketUI?.SetLocked(locked);
    }

    // 부트스트랩은 씬 로드 뒤 런타임에 설치되므로 필요할 때 찾는다.
    private BusinessBartendingBootstrap ResolveBartending()
    {
        if (_bartending != null)
            return _bartending;
        _bartending = FindFirstObjectByType<BusinessBartendingBootstrap>();
        if (_bartending != null)
            _bartending.CompositionServeRequested += HandleServed;
        return _bartending;
    }
}
