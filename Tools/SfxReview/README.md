# Slainte SFX 청취실

Unity에서 **Slainte → 품질 검증 → SFX 청취 비교**를 선택하거나, 프로젝트 루트의 `Logs/Slainte-SFX-20261217/Slainte-SFX-Review.html`을 브라우저에서 연다. 생성된 HTML에는 모든 녹음이 포함되어 있어 단독으로 사용할 수 있다. 네트워크 연결과 게임 실행이 필요 없다.

1. **순서대로 듣기**로 각 버전을 비교한다. 1·2·3으로 해당 소리만 다시 듣고 Space로 재생·정지한다. 방향키로 항목을 바꾼다.
2. 끝부분 항목에서 **끝 0.3초**를 켜면 마지막 신호 기준 최대 300ms와 뒤의 짧은 여백만 재생한다. 이 모드의 시작점은 잘린 지점이므로 원래 소리의 시작은 전체 재생으로 확인한다.
3. 판정과 메모는 브라우저의 로컬 저장소에 보관한다. 브라우저의 파일 저장 정책이나 파일 위치에 따라 기록이 공유되지 않을 수 있으므로 **결과 저장**으로 TXT를 보관한다. 판정은 게임 설정에 적용되지 않는다.

## 개발 메모

Unity 메뉴는 `Assets/_Project/Features/Bartending/Editor/SfxListeningReview.cs`에서 이 폴더의 템플릿과 원본 검증 WAV 4개를 합친다. WAV와 출력 HTML은 Git에서 제외된 Logs 아래에 있다. 다른 PC에서 청취만 할 때는 완성된 HTML 파일을 복사한다. 새 검증 녹음은 구간을 다시 확인하고 player.js의 프레임 위치와 빌더의 해시를 함께 갱신해야 한다.

Unity를 켜지 않고 프로젝트 루트에서 PowerShell로 생성할 수도 있다.

```powershell
Add-Type -Path 'Assets/_Project/Features/Bartending/Editor/SfxListeningReview.cs'
[Slainte.EditorTools.SfxListeningReview]::Build((Get-Location).Path)
```
