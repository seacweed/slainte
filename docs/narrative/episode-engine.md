# 에피소드 엔진 & 오디오

## 에피소드 (`Assets/_Project/Features/Business/Runtime/Conversation/Episode/`)

`EpisodeRunner`가 `EpisodeData` 기반 에피소드를 오케스트레이션합니다. 모든 에피소드는 영업 손님 슬롯에 배정된 인카운터로만 실행됩니다:
1. `BusinessShiftController`가 슬롯 차례에 배정 후보 중 등장 조건(`triggerCondition`)을 만족하는 에피소드를 고름(`DayScheduleResolver`, 하루 흐름은 [game-flow-design.md](../core/game-flow-design.md))
2. `EpisodeManager.TryStartBusinessEncounter(episode, onCompleted)` → `EpisodeRunner.BeginBusinessEncounter()`
3. `EpisodeRunner`가 `CharacterStage`, `DialogueController`, 선택지 UI를 구동
4. 종료 시 러너는 `OrderMode`로 되돌리고 콜백 호출 → `EpisodeManager`가 `ClearEpisode(id)`(완료 기록) → `DayFlowController.NotifyEpisodeCompleted(id)` → 영업 컨트롤러가 다음 슬롯 진행

`EpisodeRunner` 내부에서는 `GameProgress`를 항상 `Progress => GameProgress.Instance` 프로퍼티로 접근합니다 (필드 캐싱 없음).

`EpisodeRunner` 입력 차단 플래그 (모두 `CanReceiveAdvanceInput`에 포함):
- `_waitingForCharacterAnim` — 캐릭터 등장·퇴장 애니메이션 중 (시작 시 무대 비우기 및 노드별)
- `_waitingForChoice` — 선택지 대기 중
- `_waitingForDirection` — 암전 중이거나 진행 조건(`Wait~`)을 기다리는 중
- `_isTransitioning` — 선택지 슬라이드 업/다운 및 버튼 페이드 아웃 중
- `IsWaitingForChoice` (public) — `_waitingForChoice || _isTransitioning`. `InputRouter`가 이 값으로 `dialogue.Advance()` 폴스루를 차단함

카메라 포커스: 러너는 카메라를 직접 다루지 않는다. 대사를 `ShowSingleLine(DialogueLine)`으로 `speakerKey`와 함께 넘기면 `DialogueFocusPresenter`가 화자 슬롯으로 확대·이동한다. 에피소드가 끝나도 확대는 유지된다. 제조 노드는 `RequestModeChange(CraftingMode)`가 말풍선 페이드 아웃과 카메라 축소를 기다린 뒤 제조를 시작한다([character-presentation.md](../gameplay/character-presentation.md#카메라-확대-포커스-frontcamerarig)).

추가 선택지: `EpisodeChoice.condition`(`FlowCondition`, 분기와 같은 판정)이 비어 있지 않으면 선택지가 뜨는 순간 만족할 때만 표시한다(`CollectAvailableChoices`). 표시할 선택지가 하나도 없으면 오류 로그를 남기고 에피소드를 끝낸다.

선택지 표시 흐름: 말풍선 슬라이드 업 완료 후 버튼 생성. 버튼 크기 1500×80, 간격 20px. 선택 시 나머지 버튼은 즉시 투명 처리 후, 선택 버튼만 페이드 아웃(0.35s) → 슬라이드 백 → 다음 노드 진행.

에피소드 시작 시 무대는 비워지고(`ShowCharacters(null)`), 등장 캐릭터는 첫 노드의 `characters`가 정한다(오프닝 캐릭터 섹션은 폐지).
`EpisodeNode.characters: List<CharacterSlotEntry>` — 해당 노드에서 표시할 캐릭터+표정. 비어 있으면 스테이지 변경 없음.
`EpisodeNode` 제조 관련 필드:
- `requiresCrafting: bool` + `craftingTicketKey: string` — 노드 진입 시 `CraftingMode`로 전환
- `craftingOrderTarget: string` — 레시피 ID 또는 맛/분위기 태그(둘 중 뭔지는 `EpisodeCraftingBridge.ResolveOrderType()`이 `TasteMoodTagPaletteDef`에 대조해 자동 판별, 별도 타입 컬럼 없음)
- `craftingPaymentEnabled` / `craftingPaymentCurrency` / `craftingPaymentMultiplier` — 제조 완료 시 가격 지급 여부/통화/배율. CSV 작성법은 [episode-csv-guide.md](episode-csv-guide.md#nodes) 참고
- `craftingOutcomes: List<CraftingOutcome>` — 제조 결과(`CraftingJobResult`: `Good` / `MidIce` / `MidGlass` / `MidIceGlass` / `MidWrongMenu` / `Bad`)별 분기 노드/플래그/변수 변경(결과가 있는 것만 항목으로 존재, sparse). `EpisodeNode.GetNextNodeId(result)` / `GetCraftingFlag(result)` / `GetCraftingVarChanges(result)` 접근자로 조회(비어 있으면 `nextNodeId` 사용)

`EpisodeNode` 분기 필드:
- `branches: List<NodeBranch>` — 조건 분기. `{ conditionType(RequiredFlag / BlockedFlag / RequiredVar / PrerequisiteEpisode / AnyFlag), flags, varCondition, episodeId, nextNodeId }`. `EpisodeRunner.ResolveNextNodeId`가 목록을 **순서대로** `IsSatisfied(GameProgress)`(공용 부모 `FlowCondition`)로 확인해 처음 맞는 노드로 이동(목록 순서 = CSV 줄 순서 = 그래프 포트 순서)
- 하나도 맞지 않으면 `nextNodeId`(기본 흐름) 사용

`EpisodeChoice` 필드:
- `setFlags` / `clearFlags` — 선택 시 플래그 변경
- `varChanges: List<VarChange>` — 선택 시 수치 변수 증감. `{ varName, delta }`

`EpisodeTriggerCondition`(등장 조건) 필드: `minDay`, `minMoney`, `requiredFlags`, `blockedFlags`, `prerequisiteEpisodeIds`, `requiredVars`(`VarCondition`: `varName`, `op`, `threshold`), `requiredCustomerAppearances`. 모두 AND이며 `ProgressConditionEvaluator.IsMet()`이 판정합니다.

제조 완료는 `EpisodeRunner.NotifyCraftingCompleted(CraftingJobResult result)` 호출로 처리합니다. `node.craftingOrderTarget`이 있으면 `EpisodeCraftingBridge`가 영업과 동일한 자동 판정 세션(`BusinessOrderSessionController`)을 실행해 결과를 `CraftingJobResult`로 변환하고, 기술적 초기화 실패 시에만 `CraftingJudgeUI`의 6개 버튼(Good/Mid-Ice/Mid-Glass/Mid-Ice+Glass/Mid-WrongMenu/Bad) 수동 판정으로 폴백합니다(`CraftingJudgeUI`는 `EpisodeRunner.IsUsingManualCrafting`이 true이고 `CraftingMode`일 때만 노출되는 레거시 디버그 패널 — `craftingOrderTarget`이 팔레트에 없는 오타 태그라 레시피 조회에 실패하는 경우도 이 폴백을 타므로, 의도치 않게 이 패널이 뜬다면 태그 오타부터 의심할 것). `craftingOrderTarget`이 없는 노드는 처음부터 수동 판정 경로만 사용합니다. 자세한 매핑 규칙은 [business-interactions.md](../gameplay/business-interactions.md#에피소드-제조-노드-판정-episodecraftingbridge) 참고.

`EpisodeData.settlementRewards: List<EpisodeSettlementReward>` — `{ requiredFlag, label, amount }` 목록. `EpisodeRunner`가 에피소드 정상 종료 시 각 항목의 `requiredFlag`가 서 있는지 확인해, 켜져 있으면 `GameProgress.AddSettlementReward(label, amount)`로 그날 정산 화면에 커스텀 보상 줄을 추가합니다(정산 시점 지급). CSV 작성법은 [episode-csv-guide.md](episode-csv-guide.md#settlement_rewards) 참고.

### 연출 명령 (`EpisodeNode.directives`)

CSV `#NODE_DIRECTIONS`([작성법](episode-csv-guide.md#node_directions))의 암전·오버레이·잠금·조작 대기를 실행한다.

| 스크립트 | 책임 |
|---|---|
| `EpisodeDirective` / `EpisodeDirectiveRules` | 명령 데이터와 해석 규칙(목록 구분자, 진행 조건 판별, 경고 문구). 코덱·컴파일러·인스펙터·런타임이 함께 사용. enum은 정수로 저장되므로 **끝에만 추가** |
| `EpisodeRunner` | 노드 안에서의 실행 순서(상태 명령 → 캐릭터 → 진행 조건 준비 → 오버레이 → 대사)와 암전 노드(`RunBlackout`) |
| `EpisodeDirector` | 명령을 각 기능에 연결. 연습 제조 시작·종료, 진행 조건 판정, 종료 시 전체 복구(`ResetAll`) |
| `EpisodeStagePresenter` | 화면 표시(암전, 오버레이, 배경, 소품)와 시간 설정 |
| `EpisodeStageCatalog` | 키 → 스프라이트/소품 연결표. 빌드에서 빠지지 않도록 씬이 직접 참조 |
| `BartendingItemAccess` | 사용할 수 있는 아이템 목록. `BusinessBartendingBootstrap.ItemAccess`로 접근하고 두 진열 공간과 디스펜서가 따름 |
| `BusinessBartendingBootstrap.Practice` | 연습 제조 규칙(재고 미차감, 단계별 서빙 허용, 빈 잔 제출 차단, 대화창이 열린 채 조작 허용) |

- **암전**: 검은 동안 상태 명령과 다음 노드의 캐릭터를 미리 적용한다. 다음 노드가 없으면 검은 화면에서 에피소드를 끝내고, 밝아지는 연출은 `EpisodeStagePresenter`의 자체 코루틴이 마무리한다.
- **연습 제조**: `CraftingMode`로 바꾸지만 주문 세션은 만들지 않는다. 진행 조건이 끝나면 조작만 막고 제조대는 남겨 두며, 서빙·암전·선택지·제조 노드·에피소드 종료에서 닫는다. 제조대가 10초 안에 준비되지 않으면 오류를 남기고 클릭 진행으로 바꾼다.
- **안내 말풍선**: 연습 제조 대기 중의 대사는 `DialogueBubbleStyle.Hint`로 화면 위쪽(`DialogueController.hintBubbleTopY`)에 뜨고 클릭을 통과시킨다.
- **복구**: 정상 종료와 강제 완료 모두 `FinishEncounter` → `ResetAll`을 지난다. 새 유지형 명령을 추가하면 여기서도 되돌려야 한다.

## 오디오 (`Assets/_Project/Core/Runtime/Audio/`)

`AudioManager` (`MonoSingleton<AudioManager>`). BGM 크로스페이드를 담당합니다:
- `PlayBgm(string clipName, float fadeDuration)` — `Resources/Core/Audio/BGM/{clipName}` 클립을 로드해 재생. 이미 같은 클립이 재생 중이면 무시. 두 `AudioSource`(bgmSourceA/B)를 교대로 사용해 크로스페이드 처리
- `StopBgm(float fadeDuration)` — 현재 재생 중인 BGM을 페이드아웃 후 정지
- Inspector에서 `bgmSourceA` / `bgmSourceB`를 직접 연결하거나, 비워두면 자동 생성

`EpisodeNode` BGM 필드:
- `bgmCommand: BgmCommand` — `None`(변경 없음, 기본값) / `Play`(재생) / `Stop`(정지)
- `bgmClipName: string` — `Play`일 때만 사용. 확장자 없는 파일명 (`Resources/Core/Audio/BGM/` 기준)

`EpisodeRunner`가 노드 진입 시 `ApplyBgmCommand()`를 호출해 `AudioManager`에 위임합니다.

BGM 클립은 `Assets/Resources/Core/Audio/BGM/` 폴더에 배치해야 합니다.

### SFX

BGM과 완전히 분리된 채널이다 — BGM은 무한 반복 + 크로스페이드(교체 시 이전 곡이 페이드아웃되며 끊김), SFX는 원샷 재생(반복 없음, 여러 개 겹쳐도 서로 안 끊김, BGM을 전혀 건드리지 않음). SFX를 재생하려고 `bgmCommand`를 같이 쓰면 안 됨 — BGM 크로스페이드가 발동해 기존 BGM이 멈추고 그 클립이 무한 반복되어 버림.

`AudioManager`:
- `PlaySfx(string clipName, float volume = 1f)` — `Resources/Core/Audio/SFX/{clipName}` 클립을 로드해 BGM과 별도인 전용 `AudioSource`(`sfxSource`)에서 `PlayOneShot`으로 재생
- `sfxSource`는 `bgmSourceA`/`B`와 마찬가지로 Inspector에서 직접 연결하거나 비워두면 자동 생성(단, `loop = false`로 생성됨)

`EpisodeNode` SFX 필드:
- `sfxCommand: SfxCommand` — `None`(기본값) / `Play`. `Stop`은 없음(원샷은 알아서 끝남)
- `sfxClipName: string` — `Play`일 때만 사용. 확장자 없는 파일명(`Resources/Core/Audio/SFX/` 기준)

`EpisodeRunner`가 노드 진입 시 `ApplyBgmCommand()`와 같은 자리에서 `ApplySfxCommand()`도 호출.

SFX 클립은 `Assets/Resources/Core/Audio/SFX/` 폴더에 배치해야 합니다(BGM 폴더와 별도).

CSV/노드 그래프 에디터에서의 작성법은 [episode-csv-guide.md](episode-csv-guide.md#nodes), [narrative-graph-editor.md](narrative-graph-editor.md) 참고.
