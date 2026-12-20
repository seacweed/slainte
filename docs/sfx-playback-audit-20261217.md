# Slainte SFX 재생 조사 · 2026-12-17

기준은 boguk12의 1606d6ee와 12월 14일 피드백이다. 회의록에서 팀이 구현 문제로 의심한 항목은 테스트 결과에 따라 아래에 분류했다. [회의록](https://docs.google.com/document/d/18Fz3duD6nkt11ew_uvgbkiO2smw_qS4yFiLTtdjJ_l4/edit?tab=t.g33xej88rt2t) · [사운드 문서](https://docs.google.com/document/d/1ugHmMTC7Lm8EoM1NE4S3HbdzGf45ZaBUjdZlUbZXscU/edit?tab=t.hwxsuo0m9a6)

## 재생 경로와 검사 조건

- CoreScene의 AudioManager는 MonoSingleton으로 유지된다. Inspector에서 비어 있는 소스는 Awake에서 BGM_A, BGM_B, SFX 자식으로 만든다. BGM 크로스페이드의 Stop은 BGM 소스에만 적용된다. SFX는 하나의 2D 소스에서 PlayOneShot을 쓰며 게임 오브젝트를 수납해도 이 소스는 살아 있다. 원샷마다 AudioSource를 풀에 반환하거나 다른 clip으로 교체하는 로직은 없다.
- Assets/Resources/Core/Audio/SFX/의 이름을 사용해 Resources.Load한 결과를 캐시한다. SlainteSfx.PlayVariant는 로드 성공 순서의 k번째 후보를 1/k 확률로 교체하는 저수지 샘플링을 사용한다. 모든 후보에 동일한 최종 확률이 주어진다. 유효 후보가 없으면 조용히 반환한다.
- 프로젝트의 SFX 38개는 임포트 설정이 같고 Unity에서 모두 Loaded였다. MP3 원본, 스테레오 44.1 kHz, Decompress On Load, Vorbis 품질 1, 원본 샘플레이트 유지, Force To Mono 및 백그라운드 로드 해제, 플랫폼 오버라이드 없음. 프로젝트 Master 1, 실제 보이스 32, 가상 보이스 512. 재생한 FX의 volume, pitch, 원샷 배율은 각 1이며 출력 AudioMixerGroup은 비어 있다. 별도 .mixer 파일은 발견되지 않았다. BusinessScene의 대사 타이핑은 별도 소스에서 pitch ±0.06을 적용한다.
- 검사 사본의 Production/BusinessScene에서 실제 주문을 통해 GPU 제조에 진입했다. 임시 검증 코드에서만 난수 시드를 1426으로 고정하고 이벤트가 발생할 때만 기록했다. 게임 소스의 활성 상태와 발음 종료 확인에는 실제 Unity AudioRenderer의 48 kHz 스테레오 출력을 사용했다. 타이밍 검사는 실제 경과 시간과 캡처 시계를 맞췄다. 빠른 오프라인 녹화에서는 unscaledTime 기준 쿨다운이 실제보다 길어지는 현상이 있어 해당 실행의 얼음 및 따르기 횟수는 제외했다.
- 외부 비교는 FFmpeg로 원본 MP3를 디코딩하고 Windows 출력 장치로 한 번 재생했다. Unity 단독 비교에서는 별도 AudioSource를 사용했다. 게임 이벤트 비교에서는 다른 소스의 음악과 대사를 음소거하고 실제 SFX 경로를 녹음했다. BGM 동시 재생 검사는 두 BGM 소스를 다시 활성화했다. 측정과 사람의 청취 판정은 구분했다. 사람의 청취 승인은 아직 없다.

## A. 끝부분과 평가 음량

**원샷 조기 중단은 미확인.** 병 두 종류를 포함한 Hover 진입 직후 이탈 8회, 잔 수납 직후 비활성화 1회, 호스 얼음 12회, 평가 세 종류를 검사했다. 평가는 임시 컨트롤러에 각 등급을 넣어 실제 PresentPendingResult를 호출했다. 단독 출력과 이벤트 출력은 시간 정렬 후 전체 및 마지막 유효 40 ms에서 상관계수 1.00000을 기록했다. 병 Hover에 화면 클릭을 겹친 4회에 이어 별도 검사에서 대상 7종 각각의 재생 도중 같은 소스에 화면 클릭을 겹쳤다. 실제 출력 기준 클릭 시작은 42.7–64.0 ms 뒤였다. 클릭 파형을 빼면 전체와 마지막 40 ms의 단독 재생 대비 상관계수가 7종 모두 1.00000이었다. 최대 표본 오차는 3.0×10⁻⁸ 미만이었다. 이 조건에서 재생 수명이나 공통 페이드 변경을 뒷받침하는 조기 중단은 없었다.

| 파일 | 원본에서 측정한 특징 | 분류와 사운드팀 검토 사항 |
|---|---|---|
| sfx_midjob | 끝부분에 -50 dBFS 미만 약 344 ms가 남음 | 음량 차이는 원본 음원. 잔향 인상은 미확인. 감쇠 속도와 평가 3종의 체감 크기를 별도로 검토 |
| sfx_bottle_1 | 마지막 10 ms RMS -30.4 dBFS, 끝 샘플 약 +0.040 | 원본 음원. 잔향이 남아 있는 파일 끝과 편집점을 우선 확인 |
| sfx_bottle_2 | 마지막 10 ms RMS -57.0 dBFS, 끝 샘플 약 -0.004 | 미확인. 첫 파일보다 약한 종료 신호이며 잔향 인상은 청취 필요 |
| sfx_return | 10 ms 단위 RMS가 약 -22에서 -62 dBFS까지 약 40 ms 만에 감쇠 | 원본 음원의 짧은 감쇠 확인. 수납음 잔향 길이를 검토 |
| sfx_ice1, 2, 3 | 240–250 ms에서 다음 10 ms 구간으로 각각 약 -27→-65, -29→-89, -34→-70 dBFS. 첫 유효 신호 전 약 24–27 ms 여백 | 원본 음원의 급격한 감쇠 확인. 어택과 끝부분을 함께 검토. 첫 부분의 청감상 끊김은 미확인 |

평가 음량은 각 클립 구간의 통합 LUFS로 비교했다. 원본과 Unity는 디코더 및 임포트 과정에서 파형 차이가 있어 별도 측정했다. 예를 들어 병 1·2의 외부 디코딩 길이는 253·346 ms, Unity 로드 길이는 313·418 ms였다. 파형의 시작을 맞춘 뒤 비교했다.

| 평가 | 외부 원본 | Unity 단독 | 게임 평가 이벤트 |
|---|---:|---:|---:|
| Good | -16.71 | -17.28 | -17.28 |
| Mid | -33.39 | -33.59 | -33.59 |
| Bad | -28.53 | -28.61 | -28.61 |

Mid 원본은 Good보다 약 16.7 LU, Bad보다 약 4.9 LU 낮다. 세 이벤트의 재생 배율은 동일하다. 음량 목표는 사운드팀이 결정해야 한다.

## B. 가니쉬 진입음

**Unity 구현. 두 번째 후보 제거 확인, 승인 음원 식별 보류.** IngredientSlot.prefab은 IngredientSlotUI를 사용한다. 관련 음원 GUID를 직접 참조하는 Scene, Prefab, ScriptableObject나 이를 바꾸는 Prefab Override는 발견되지 않았다. SelectionSlotUI는 포인터 진입 시 hovered와 소유자 조건을 확인하고 1회 호출한다. 기존 분기는 가니쉬에 sfx_hover_grnsh와 sfx_hover_grnsh_2를 무작위로 선택했다.

두 가니쉬를 빠르게 번갈아 각 50회 진입했다. 수정 전 두 번째 후보는 garni_1001에서 28회, garni_1002에서 20회였다. 수정 후 각각 0회다. 같은 슬롯에서 이중 진입을 보내고 5.1초간 매 프레임 진입을 반복한 유지 검사에서도 1회만 재생했다. 병과 잔 Hover 및 가니쉬 두 클릭 후보는 별도 경로다.

프로젝트에는 문서명 sfx_garni_hover 파일이 없다. 해당 이름을 우선 로드하고 현재는 기본 파일 sfx_hover_grnsh 하나에 연결한다. 따라서 이름 그대로 sfx_garni_hover만 재생해야 한다는 승인 기준은 아직 충족하지 못했다. 이 파일이 승인본과 동일한지는 사운드팀 확인이 필요하다. 원래 두 클릭 후보의 무작위 선택은 유지했다. 오렌지·레몬 껍질별 고유 클릭 제작과 매핑은 별도 항목이다.

## C. 얼음

**특정 음원 누락은 미확인.** 실제 파일명은 sfx_ice1, sfx_ice2, sfx_ice3이다. 각 .meta GUID는 아래와 같으며 전부 Resources에 등록된 서로 다른 음원이다.

| 파일 | GUID | 고정 시드 호스 12회 |
|---|---|---:|
| sfx_ice1 | 008705b56ae5462284e6136681fe80a2 | 3 |
| sfx_ice2 | 52c5e237004b466cb0dd926f7cac642b | 5 |
| sfx_ice3 | af9bbdaf281a4f968aca6e974fd73a23 | 4 |

세 파일 모두 단독 재생과 생성 이벤트 출력에서 확인했다. 유효 후보 3개의 이론상 확률은 각 1/3이다. 순차 순환이나 직전 파일 제외 규칙은 없다. 같은 소리가 연달아 나올 수 있다. 호스는 생성 성공 직후 호출하며 실제 3.2초 유지 검사에서 얼음 10개, 효과음 10회였다. 얼음통도 성공적인 생성 뒤 같은 후보를 사용한다. 공통 최소 간격 0.25초, 호스 설정 0.3초, 얼음통 기본값 0.18초라서 얼음통은 일부 생성이 간격 제한에 걸린다. 직접 얼음통을 집어 135도로 기울여 4.3초 유지했을 때 20개 생성에 10회 재생됐다. 1·2·3번이 각각 3·3·4회였다. **생성마다 소리가 나지 않는 원인은 Unity 구현의 재생 간격 제한**이다. 특정 클립이 빠진 증상은 재현되지 않았고 얼음마다 발음하라는 규칙도 없어 재생 간격과 선택 로직은 유지했다.

## D. 액체 따르기

**복합 원인. 비교 구현 및 자동화 검증 완료, 실제 청취 결정 보류.** FixedUpdate 뒤 TickLiquid가 병의 Emit을 호출한다. 병은 EmitBottle에서 GPU가 수락한 입자만 잔량에서 차감하고 한 틱의 합계가 양수일 때 사운드를 요청한다. 온수는 consumed > 0일 때 같은 경로를 탄다. Production 호스는 얼음 전용이다. 커피 가루 item_1015는 기존 0.5초 간격 원샷으로 분리했다.

- 기존 방식은 다섯 가지 중 하나를 0.25초 이상의 간격으로 원샷 재생한다. 5초간 100 ml 유출 시 19회 시작했다. 파일은 각각 130.6 ms라서 앞 소리의 강제 재시작·겹침은 관측되지 않았다. 각 클립 양끝에 약 25–30 ms의 여백이 있다. A 녹음에서 -50 dBFS 아래로 40 ms 이상 떨어진 내부 간격 18개의 중앙값은 약 192 ms다.
- 비교 방식은 실제 첫 유출 시 전용 소스를 한 번 시작하고 유출이 진행 중이면 같은 소스를 유지한다. 입자 분량이 쌓이는 중에는 기존 물줄기 상태를 참조한다. 80 ms의 유예 후 80 ms 동안 소리를 줄인다. 종료 중 다시 유출되면 같은 소스의 음량이 회복된다. 오브젝트가 비활성화될 때는 즉시 정리한다. 일반 SFX 소스에는 Stop이나 페이드를 적용하지 않는다.
- Unity 에디터의 BusinessScene에서 주문을 받고 제조 모드에 진입한 뒤 실행 중인 FluidExperimentWorld의 **Pour Loop Preview**를 사용한다. 붓기 전에 None이면 A, sfx_pour_3를 넣으면 B다. 새 연속 음원이 도착하면 같은 필드에서 시험할 수 있다. 이 비교 기능은 에디터 전용이다. 일반 빌드에서는 기존 재생이 기본이다.
- B에서는 5초 유출에 시작 1회, 내부 저음량 간격 37개, 중앙값 약 55 ms였다. 각 원본의 끝과 시작 샘플 사이 진폭 차이는 0.0001 미만이었다. 파일 자체에 여백과 단발성 물방울이 들어 있어 짧은 소리가 더 자주 반복된다. 이 수치만으로 자연스러워졌다고 판정할 수 없다. 사운드팀에는 앞뒤 무음이 없고 경계의 음색·레벨이 이어지는 수 초 길이의 지속 유출 루프를 요청한다. 시작·종료 질감이 따로 필요하면 개별 짧은 클립으로 받는다.
- 30·60·120 FPS × 0.2·1·5·15초 12개 조합에서 각 1회 시작 후 종료했다. 1초 이상 구간은 110도에서 123도로 바꿨다. 짧은 유출 흔들림, 감쇠 중 재유출, 제조 일시정지 후 재개에서 같은 소스를 유지했다. 0.15초 유출과 0.25초 중지를 4회 반복했다. 재료 소진·수납·빈 병·유출 오브젝트가 들어 있는 추가 씬 언로드·제조 세션 종료를 확인했다. 병을 놓은 뒤에도 실제 유출 중에는 재생됐고 잔량이 0이 되면 종료했다. 전체 전용 소스 시작과 정지는 각각 22회다.

## 회귀 및 한계

- Unity 6000.3.5f2 Windows DX11 제조 통합 검사 통과. 병 집기와 유출, 잔 보관과 복구, 서빙과 평가, 보상 중복 방지, 영업과 에피소드 간 재사용을 확인했다. 별도 오디오 검사에서 병과 잔 Hover, 가니쉬 클릭 두 후보, 가루, 닫힌 셰이커 방향 전환, 레시피북 열기·닫기, 주문음과 BGM 동시 재생을 확인했다.
- 첫 격리 사본에서 UnityEditor.Search.SearchDatabase 예외가 발생했다. 원본 프로젝트의 UserSettings/Search.index를 사본에도 적용한 후 최종 오디오 검사와 일반 통합 검사에서 그 예외, 스크립트 컴파일 오류, AudioManager 클립 누락 경고는 검출되지 않았다.
- 앰비언스 전용 음원과 재생 경로는 찾아내지 못했다. 앰비언스, 에디터 밖 플레이어 빌드, 실제 장치별 믹스, 모든 32개 실제 보이스를 넘기는 부하, 사운드 담당자의 청취 판정은 미검증이다. 이번 검사에서는 프로젝트의 원본 MP3나 임포트 설정, 전역 음량·피치, 유출 물리와 얼음 선택 규칙을 변경하지 않았다.

## 변경 파일 및 비교 자료

경로는 Assets/_Project 기준이다.

- Features/Bartending/Runtime/IngredientSelection/IngredientSlotUI.cs와 Features/Bartending/Runtime/Integration/CraftingSfx.cs에서 가니쉬 Hover 단일 선택과 비교용 유출 재생을 처리한다.
- Core/Runtime/Audio/AudioManager.cs에서 비교용 소스에 기존 SFX 라우팅과 음량·피치를 전달한다.
- Features/Bartending/FluidGpuExperiment/Runtime/ 아래 FluidExperimentWorld.cs가 에디터 입력을 제공한다. FluidExperimentBody.cs 및 FluidExperimentDispenser.Emission.cs가 유출 성공을 연결한다.

로컬 검사 자료는 Logs/Slainte-SFX-20261217/에 있다. 01-original-solo-event.wav는 Good, Mid, Bad, bottle_1, bottle_2, return, ice1, ice2, ice3 순으로 각 원본 → 단독 → 이벤트가 이어진다. 02-pour-A-B.wav는 기존 방식 → 연속 비교 방식, 03-garnish-hover.wav는 남긴 기본 후보 → 제외한 두 번째 후보, 04-ice-hose.wav는 실제 호스 연속 생성이다. 비교 녹음에 음량 정규화를 하지 않았다.

검증은 격리 사본에만 넣은 임시 계측으로 수행했다. 아래 명령의 마지막 옵션은 계측용이며 일반 통합 검사는 해당 옵션 없이 실행했다. 로그의 object는 이벤트를 발생시킨 슬롯·컨트롤러·도구 등의 인스턴스 ID다. PlayOneShot의 개별 종료 콜백 대신 녹음과 파형을 대조했다. busyAtEnd는 공용 SFX 소스 상태이고 비교 전용 소스 상태는 각 구간의 playing 열과 play/stop 이벤트에 기록했다.

```text
Unity.exe -batchmode -force-d3d11 -screen-width 1280 -screen-height 720 -projectPath <격리 사본> -executeMethod Slainte.EditorTools.GpuCraftingIntegrationValidator.RunPlayModeBatch -audioProbe
```

로컬 자료 중 final-comparison.tsv와 paced-comparison.tsv는 변경 후와 전의 단독·이벤트 파형 비교다. interference.tsv는 7종 중첩 재생 분석, bucket.txt와 bucket-events.tsv는 얼음통 추가 검사다. before-events.tsv와 after-events.tsv에는 클립, 시간, 재생 소스, 종료 사유를 남겼다. integration.txt는 계측 없이 실행한 제조 통합 검사 결과다.

계측을 재현할 때는 현재 수정본의 독립된 사본에만 final-probe.patch 또는 bucket-probe.patch 중 하나를 git apply로 적용한다. 첫 패치는 종합 오디오 검사, 둘째는 얼음통과 중첩 검사다. 환경 변수 SFX_RUN은 사본의 부모 폴더 아래 새로 쓸 결과 폴더 이름으로 지정한다. 두 패치는 현 수정본에서 git apply --check로 적용 가능 여부를 확인했다. 프로젝트에 상시 진단 코드를 남기지 않았다. 비교 자료와 패치는 로컬 Logs에만 보관하므로 Git으로 공유되지 않는다.
