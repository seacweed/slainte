# 씬 구조

기준일: 2026-08-09

## 1. Build Settings

| 순서 | 씬 | 역할 |
|---:|---|---|
| 0 | `Assets/_Project/Scenes/Production/MainMenuScene.unity` | 새 게임 진입 |
| 1 | `Assets/_Project/Scenes/Production/CoreScene.unity` | 영속 서비스와 페이드 |
| 2 | `Assets/_Project/Scenes/Production/BusinessScene.unity` | 에피소드·영업·제조 공용 |
| 3 | `Assets/_Project/Scenes/Production/RestScene.unity` | 보드·상점·현황 |

`CoreSceneAutoLoader`가 플레이 전에 CoreScene을 추가 방식으로 로드한다. 전체 흐름 QA는 `MainMenuScene`, 주문·제조 단독 QA는 `BusinessScene`, 휴식 UI QA는 `RestScene`에서 시작한다.

에디터 도구의 제품·개발 씬 경로는 `Assets/_Project/Shared/Editor/ProjectScenePaths.cs`에서 한곳에 관리한다.

## 2. CoreScene

```text
CoreScene
├── GameManager
├── SceneTransitionManager
│   └── Fade Canvas / CanvasGroup
├── EpisodeManager
├── DataManager
├── AudioManager
└── 런타임 생성 가능
    ├── DayFlowController
    └── GameProgress
```

`MonoSingleton<T>.Instance`는 해당 컴포넌트가 없으면 새 GameObject를 만든다. Hierarchy에 보이지 않더라도 런타임에 존재할 수 있다.

## 3. BusinessScene의 정적 구조

```text
BusinessScene
├── GameSystems
│   ├── GameModeManager
│   ├── InputRouter
│   ├── DragManager
│   └── BusinessBartendingBootstrap
│
└── Canvas [ScreenSpace-Overlay]
    ├── FrontWorldPanel        (모든 모드에서 표시)
    │   ├── FrontCameraRig     (이 RectTransform 전체가 이동하는 단위 — 아래 순서가 그리기 순서)
    │   │   ├── BarBackground  (바 배경 — 상하좌우 60px 여백까지 늘림)
    │   │   ├── CustomerStage  (CharacterStage — 영업/에피소드 공용)
    │   │   ├── TableBackground (table_storage_background — 술장 배경, y 50~350, 상판 미포함)
    │   │   ├── BarCounter     (table_crafting — 제조 상판 y 350~600, 윗변이 서빙 판정 아래 경계 + TableSlots: 런타임 슬롯 간격·배율 가이드, 지우지 말 것)
    │   │   ├── EpisodeProp    (EpisodePropView — 에피소드 소품, 평소 비활성)
    │   │   ├── IngredientSelection  (IngredientSelectionUI — 술장 가운데, 항상 표시, 제조 중에만 조작, A/D 대분류 전환)
    │   │   ├── ToolSelection  (ToolSelectionUI — table_storage_glass_tool 배경, 왼쪽 잔·오른쪽 도구 진열)
    │   │   ├── CraftingSpace  (CraftingTable(table_bottom) + CraftingSlotRow(물리 바닥 y 470) + 런타임 BartendingViewport)
    │   │   ├── OrderTicketPanel (OrderTicketUI — 플레이어가 여닫지 않음. OrderMode 대사 종료·CraftingMode 진입 시 자동 open, EpisodeMode에서 슬라이드 닫힘)
    │   │   └── RecipeBookPanel  (RecipeBookUI — Q/버튼 토글, EpisodeMode에서 잠금)
    │   └── EpisodeRunner      (EpisodeDirector·EpisodeStagePresenter 포함, FrontCameraRig 밖 — 카메라 이동 영향 없음)
    ├── EpisodeImageOverlay    (어두운 막 + 안내 그림 — 말풍선보다 아래, 레이캐스트 안 받음)
    ├── DialoguePanel          (모든 모드에서 표시 — 도감·주문서보다 위에 그려짐)
    │   ├── DialogueController (공용 대화 렌더러)
    │   └── ChoiceContainer    (선택지 버튼 동적 생성)
    ├── CraftingJudgePanel     (CraftingJudgeUI, CraftingMode에서만 표시 — 임시 판정 버튼 6개, goodjob/badjob/midjob 4종)
    │   ├── GoodJobButton
    │   ├── MidIceButton
    │   ├── MidGlassButton
    │   ├── MidIceGlassButton
    │   ├── MidWrongMenuButton
    │   └── BadJobButton
    ├── EpisodeBlackout        (암전 — HUD를 제외한 화면 전체를 덮음)
    └── HUD
```

`CraftingJudgePanel`은 이전 수동 Good/Bad 디버그 UI다. 공용 주문 세션이 초기화되면 `BusinessFlowBootstrap`이 비활성화한다.

## 4. BusinessScene의 런타임 생성 구조

### 영업 조립

`BusinessFlowBootstrap`은 씬 로드 후 `BusinessFlow` GameObject를 만들고 다음 컴포넌트를 추가한다.

```text
BusinessFlow (런타임)
├── BusinessFlowBootstrap
├── BusinessOrderSessionController
├── BusinessOrderSessionUI
└── BusinessShiftController
```

씬에서 `GameModeManager`, `CustomerSpawner`, `DialogueController`, `OrderTicketManager`, `BusinessBartendingBootstrap`, 루트 Canvas를 찾아 연결한다.

### 제조 세션

`CraftingMode`에 들어가면 `BusinessBartendingBootstrap`이 별도 물리 월드를 만든다.

```text
BartendingRuntime (런타임)
├── 전용 Orthographic Camera
├── RenderTexture / BartendingViewport
├── LiquidPool
├── 물리 슬롯들              (줄 중심 = CraftingSlotRow, 없으면 BarCounter)
├── 술 선택 공간에서 꺼낸 BottleController·GarnishController들
├── 도구 공간용 캐비닛 슬롯(__ToolCabinetSlots)과 대기 중인 잔·도구 인스턴스
├── BeakerController
├── CobblerShaker
│   └── CobblerShakerTechniqueController
├── StirringRodController
└── GlassController
    ├── VesselLiquidTracker
    └── GlassSteamEmitter
```

제조 모드를 벗어나면 이 루트를 제거한다. 슬롯에 남은 병의 잔량은 자동으로 술장 재고에 합쳐진다([ingredient-selection.md](../ui/ingredient-selection.md#재고-규칙)).

## 5. 카메라 추종 UI

`FrontCameraRig`(2560×1440)는 대화 중 화자 슬롯으로 확대·이동하고, 제조에 들어가기 전에만 QHD 전체로 돌아온다([character-presentation.md](../gameplay/character-presentation.md#카메라-확대-포커스-frontcamerarig)). `DialoguePanel`만 리그 밖이라 확대되지 않는다. 술 선택 공간·도구 공간·제작 공간과 `OrderTicketPanel`·`RecipeBookPanel`은 리그 안에 있어 배경과 같은 비율로 함께 확대·이동한다(확대 중에는 아래 140px이 잘리고 좌우로 밀릴 수 있음, 제조 중에는 항상 전체 화면).

단축키: 도감 Q, 대분류 전환 A/D(제조 모드). 주문서는 단축키·클릭으로 여닫을 수 없다.

## 6. 모드별 표시

| UI | OrderMode | EpisodeMode | CraftingMode |
|---|---:|---:|---:|
| FrontWorldPanel | 표시 | 표시 | 표시 |
| DialoguePanel | 표시 | 표시 | 표시 |
| ChoiceContainer | 숨김 | 표시 | 숨김 |
| 주문서 | 조작 가능 | 잠금·닫힘 | 조작 가능 |
| 레시피북 | 조작 가능 | 잠금·닫힘 | 조작 가능 |
| 술 선택 공간 | 내려가 가려짐 | 내려가 가려짐 | 올라옴·조작 가능 |
| 제조 물리 월드 | 없음 | 없음 | 생성 |

## 7. RestScene

```text
RestScene
├── 배경 상호작용 오브젝트
│   └── ObjectInteraction (상점, TV)
├── ShopUIManager
│   ├── 카테고리
│   └── ItemSlotUI 동적 생성
├── NextDayButton (UI Button, 임시 — 작전판 대체)
├── TooltipManager
└── ResetGameButton
```

에피소드 사진 위치는 `GameProgress`의 board slot 데이터로 유지된다. 상점 구매는 현재 로그만 남기며 돈·재고 저장과 연결되지 않았다.

## 8. 씬 전환 규칙

```text
MainMenu → BusinessScene(Episode)
BusinessScene(Episode) → 같은 BusinessScene(Business)
BusinessScene(Business) → RestScene
RestScene → BusinessScene(Episode)
```

에피소드에서 영업으로 바뀔 때는 같은 씬이 이미 로드되어 있으므로 `SceneTransitionManager`가 재로드하지 않고 `BusinessFlowBootstrap.StartBusinessSequence()` 콜백만 실행한다.

## 9. 리뷰 주의점

- 런타임 생성 컴포넌트는 Edit Mode Hierarchy에 보이지 않는다.
- CoreScene과 서브 씬 양쪽에 같은 `MonoSingleton` 컴포넌트가 있으면 중복 객체가 제거될 수 있다.
- 씬·Prefab YAML에 남은 이전 컴포넌트 참조는 Unity Inspector의 Missing Script로 별도 확인한다.
- `Sample_*` 씬은 빌드 흐름이 아니라 QA 자료다.
