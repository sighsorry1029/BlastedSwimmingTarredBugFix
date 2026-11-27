# Blasted 월드 건축물 메시 병합 개발 인계

2026-11-26 · 작업 위치 `C:\Users\blizz\RiderProjects\BlastedSwimmingTarredBugFix`

목표는 대형 기지에서 **이미 월드에 지어진 건축물**을 클라이언트가 그리는 비용을 줄이는 것이다. 현재 구현은 선별한 원본 렌더러를 셀별 병합 메시로 교체한다. 사용자에게 제시한 배포 권고는 **개발과 비교 측정은 Blasted에서 계속하고, 정식 배포 대상으로 결정하면 클라이언트 전용 standalone으로 분리**하는 것이다. 분리는 아직 결정·구현되지 않았다. Homestead는 청사진 미리보기를 계속 담당한다.

## 현재 클라이언트 설정

`[Client rendering]`에서 새 설정의 기본값은 `Building render mode = true`, `Building render benchmark = false`다. 기존에 저장한 값은 유지한다. `Building render mode`를 켜면 병합과 근거리 불투명 재질의 색상 차이 허용을 함께 적용하고, 끄면 원본 렌더링으로 돌아간다. `Building render benchmark`는 한 번의 Off → On → Off 비교를 요청한다. 조작과 로그 판독은 아래 [재현 절차](#재현-절차와-합격-기준)에 있다. 날짜와 빌드 해시가 붙은 아래 기록에서 별도 색상 설정이나 콘솔 명령을 언급한 부분은 해당 빌드에서 측정할 당시의 절차다.

## 2026-11-27 ESP 건축물 툴팁과 병합

ESP 1.41은 기존 `Hoverable`이 없는 건축물에 `WearNTear.Awake` 후처리로 `ESP.CustomHoverText`를 붙인다. 툴팁을 설정에서 꺼도 컴포넌트는 붙는다. Blasted는 BepInEx에 등록된 ESP 어셈블리와 실제 루트 컴포넌트의 타입을 확인한 뒤, 선언된 메서드가 원본 `Hoverable` 인터페이스 구현뿐인 경우에 병합 검사를 계속한다. 자식의 호버 스크립트와 다른 상호작용 컴포넌트, 재질 변경은 기존 검사 대상이다. 향후 ESP가 같은 호버 메서드 안에서 렌더러를 조작하게 되면 그 본문과 호출 대상을 다시 확인해야 한다.

같은 반복 기지 저장본과 ESP 1.41로 실행한 D3D11 호스트에서 패치 전에는 2,550개 중 병합 후보가 0개였고, 패치 후에는 2,352개였다. 바닥·긴 통나무 기둥·67도 지붕 안쪽 모서리가 각각 784개씩 후보에 들어왔다. 고정 시점에서 단계당 900프레임씩 측정했을 때 병합으로 그린 원본 슬롯은 Off → On → Off 순서로 0 → 6,272 → 0개였으며, On의 대체 렌더러는 16개였다. [패치 전 로그](C:/Users/blizz/Documents/Codex/2026-11-27/Blasted-esp-hover-world/Before/performance-Repeat-085717104.log) · [패치 후 로그](C:/Users/blizz/Documents/Codex/2026-11-27/Blasted-esp-hover-world/After/performance-Repeat-085830687.log)

같은 호스트에서 병합된 67도 지붕 안쪽 모서리의 `centerBeam`을 `Player.FindHoverObject`로 조준했다. 병합과 원본 표시에서 HUD의 ESP 추가 설명은 설정을 켰을 때 781자가 일치했고, 껐을 때 양쪽 모두 비었다. `WearNTear.Highlight` 적용 시 원본 렌더러가 강조색으로 표시됐고, `ResetHighlight` 후에는 색이 해제되고 다시 병합됐다. [툴팁·강조 실행 로그](C:/Users/blizz/Documents/Codex/2026-11-27/Blasted-esp-hover-world/InteractionNear/performance-Repeat-090029779.log)

## 2026-11-27 셀 재구축 분산과 원본 인스턴싱

Debug `AD95FB70`은 셀 하나의 재구축을 여러 프레임에 이어 간다. 대체 그룹이 준비되는 동안 원본을 표시하고 교체 직전에 메시·재질·변환·LOD·소유권을 다시 확인한다. `slowestSliceMs`는 한 프레임에서 한 셀에 연속으로 쓴 최대 시간이고 `slowestCellMs`는 한 셀에 쓴 누적 CPU 시간이다. 첫 On에서 Harmony 훅을 등록하고 기존 월드 개체를 큐에 넣는 시간은 별도로 측정한다.

혼합 기지에서 여섯 부재를 하나씩 병합하고 전체 병합에서 하나씩 제외해 대조했다. 단독 병합 시 원본 드로콜 중앙값 581–582에서 긴 통나무 기둥은 606, 지붕 안쪽 모서리는 589, 두 박공벽은 각각 593·594가 됐다. 바닥과 일반 벽은 582·581이었다. 실제 셀에서 GPU 인스턴싱이 켜진 건조·온전한 바닐라 메시와 재질이 일치하고 속성 블록이 없는 동종 그룹에만 제외를 적용한다. 긴 통나무 기둥은 6–64개, 67도 지붕 안쪽 모서리는 6–16개, 26도·45도 박공벽은 각각 8–16개다. 반복 기지에서 이득이 있던 모서리 24–64개는 계속 병합한다. [조합별 측정과 제외 조건](C:/Users/blizz/Documents/Codex/2026-11-27/Blasted-piece-ablation/results.md)

두 완성 기지의 저장 사본을 같은 카메라로 다시 열어 단계당 900프레임씩 측정했다. 반복 기지의 패치 후 드로콜 중앙값은 Off → On → Off에서 537 → 531 → 536, 평균은 627.74 → 552.99 → 615.32였다. 혼합 기지의 중앙값은 패치 전 577 → 650 → 577에서 패치 후 577 → 577 → 577이 됐고, 새로 시작한 재측정도 576 → 576 → 576이었다. 혼합 기지 두 실행 모두 2,000드로콜을 넘긴 프레임은 각 Off 5회, On 7회였다. On 평균은 양쪽 Off보다 약 11회 높았고 P99도 높았다. 이 고정 시점에서는 On에 준비된 대체 렌더러 30개가 모두 원거리 원본에 표시를 맡겼다. 별도 근거리 카메라에서는 바닥 96개와 일반 벽 36개의 원본 렌더러가 대체됐고, 네 제외 조합의 원본 렌더러는 그대로 표시됐다. 마지막 Off에 혼합 기지 원본 플래그 35,476개를 모두 대조했다.

반복 기지의 한 셀에서 연속으로 쓴 최장 시간은 33.94 → 8.38 ms, 혼합 기지는 43.75 → 12.73 ms(재측정 13.46 ms)였다. 첫 실행에서 On부터 안정화까지 반복 기지는 45 → 114프레임, 혼합 기지는 45 → 72프레임이었다. 최종 DLL에서 `StartSession` 자체가 35–42 ms 걸려 첫 활성화 프레임에는 별도 지연이 남았다. 원본 렌더러 플래그와 마지막 Off 복원, 준비 도중 Off 및 실제 부재 파괴도 확인했다. 같은 PC에 일반 Steam 클라이언트가 실행 중이었고 GPU 프레임 시간은 확보하지 못했다. [실제 호스트의 전환·안정 구간·원복 검증](C:/Users/blizz/Documents/Codex/2026-11-27/Blasted-incremental-world-check/results.md)

## 2026-11-27 불투명 건축 재질과 파괴 파편

당시 빌드에서는 `Allow building color variation`과 `blasted_batchmode color on/off`로 물체별 좌표에 따라 나뭇결·색이 달라지는 불투명 `Custom/Piece` 재질을 별도로 비교했다. 현재는 `Building render mode`를 켜면 같은 재질을 근거리 병합 후보에 포함한다. 해당 LOD 본체는 최초 전환 거리 전에 개별 원본으로 복귀한다.

가시성 기반 파편은 [BuildingFragmentVisibility](../BuildingFragmentVisibility.cs)가 `Destructible.CreateFragments`의 원본 가시성 분기를 확인한 뒤 지원한다. 해당 원본을 숨기는 동안, 같은 경계를 가진 무재질 렌더러로 Unity가 판단하는 개별 가시성을 유지한다. 파괴 직전 그룹이 해제돼도 다음 카메라가 컬링하기 전까지 필요한 가시성을 전달한다. 지원 여부를 판단할 수 없는 분기는 원본으로 표시한다. 가시성 추적에는 병합된 해당 원본 슬롯마다 렌더러 하나의 컬링 비용이 든다.

Debug `72740558`, Valheim 1.0.31 원본 808종에서 건조 후보는 색상 옵션 Off 54종, On 205종이다. 그중 바닐라 망치 밖은 각각 9종과 89종이다. [설정·상태별 집계](C:/Users/blizz/Documents/Codex/2026-11-27/Blasted-color-fragments-patch/72740558/coverage.tsv) · [실제 파괴와 원복](C:/Users/blizz/Documents/Codex/2026-11-27/Blasted-ruin-color-patch/host/results.md)

## 2026-11-27 이전 생성자 무관 월드 병합 패치 (AD0674D0)

이 빌드부터 병합과 `blasted_batchscan`은 실제 ZNetScene에 등록된 정적 WearNTear를 검사했다. 생성자 0과 루트 Piece 부재를 허용했다. 고스트, 이동체, 중첩 네트워크 오브젝트, 가시성에 따라 파편을 고르는 조각은 원본으로 표시했다. 건조한 나무 바닥도 병합하면 근거리 색과 원거리 소실 시점이 달라져 원본으로 돌렸다. 아래의 143종은 종전 DLL에서 설치자를 부여한 결과다.

원본 게임이 선택한 온전·마모·파손 모델 중 하나를 병합한다. 비 파티클과 눈 덮개는 원본 LOD에 남기고, 혼합·손상 LOD는 안전한 근거리를 벗어나면 개별 원본으로 복귀시킨다. 기존 통나무 기둥 예외는 건조·온전한 상태로 한정한다. 철 주괴 더미와 돌 울타리는 프리팹에 선언된 원본 메시·재질과 해당 셰이더 설정을 확인한다.

MaterialMan이 직접 적용한 눈과 UV 값은 존재 여부와 전체 정밀도를 보존해 같은 값끼리 그린다. 관찰하기 전의 기존 블록, 별도 재질 슬롯, 강조·미확인 값, 쓰기 경로의 추가 Harmony 패치는 원본으로 돌린다. 연속 변경 시에는 값이 안정된 후 재편입한다. 원본 블록이나 공유 재질을 지우거나 바꾸지 않는다.

Debug `AD0674D0`로 Valheim 1.0.31의 원본 자산을 사용한 D3D11 검사와 실제 로컬 호스트 시험을 수행했다. 실제 원형과 마지막 Off의 원복, 손상·수리, 정확한 눈 값과 외부 쓰기 대응의 결과는 현재 DLL에 대응하는 자료를 사용한다. [원본 자산 화면 비교](C:/Users/blizz/Documents/Codex/2026-11-27/Blasted-actual-world-materials/final-AD0674D0/results.md) · [Unity 상태 회귀 검사](C:/Users/blizz/Documents/Codex/2026-11-27/Blasted-world-static-patch/manager/BatchManagerFixture-AD0674D0.log)

생성자 0인 원본 808종 중 건조 49종, 젖음 49종, 체력 50% 마모 44종, 체력 10% 파손 47종이 최종 선택기를 통과했다. 종전 설치자 지정 건조 143종과 공통은 46종이고, 빠진 97종은 모두 원본에서 양수 `_ValueNoise`를 사용했다. 이 수치는 셀 내 밀도와 드로 절감 조건을 적용하기 전이다. [셰이더·프리팹별 전수검사](C:/Users/blizz/Documents/Codex/2026-11-27/Blasted-actual-world-materials/final-AD0674D0/census/results.md)

루트 Piece가 없는 `Ashlands_ArchRoofDamaged`는 원본 하나의 정점 비용이 10,020이어서 65,535 한도에 6개만 들어간다. 셀 안의 같은 조건의 조각들에 최소 밀도를 먼저 적용한 뒤 메시를 분할하도록 변경했다. 12개를 놓은 실제 호스트에서 근거리 본체 원본 슬롯 24개가 병합되고 471.5 m에서는 원래 LOD로 복귀했다. 원본 에셋의 고정 카메라 대조에서 이 거리의 84픽셀이 모두 일치했다. [애시랜드 지붕 거리별 화면 비교](C:/Users/blizz/Documents/Codex/2026-11-27/Blasted-actual-world-materials/final-AD0674D0/no-piece-arch/arch-results.tsv)

절차 생성된 NorthVillage에서 생성자 0인 월드 조각 2,400개 중 41개가 실제 병합 그룹에 들어갔고, 해당 카메라에서 원본 렌더러 슬롯 22개를 대체했다. 마지막 Off에서는 원본 표시가 복원됐다. CharredRuins1에서 조사한 896개는 재질·파편·스크립트 검사 후 병합된 조각이 없었다. [실제 호스트의 지역별 결과와 프레임 시간](C:/Users/blizz/Documents/Codex/2026-11-27/Blasted-static-world-patch/host-results.md)

저장된 2,352피스 기지에서 단계마다 900프레임을 측정했다. 혼합 기지의 Off → On → Off p99는 5.985 / 5.561 / 7.477 ms였다. 반복 배치 기지는 11.744 / 39.569 / 11.870 ms, 동일한 저장본과 DLL로 다시 측정했을 때는 10.445 / 10.168 / 10.269 ms였다. 초기 로딩·재구축과 안정 구간을 구분했으며 GPU 프레임 시간은 얻지 못했다. 이 측정 빌드의 병합 기본값은 Off였다.

## 2026-11-27 패치 전 원본 조사와 게임 검증

Windows 클라이언트 1.0.30·1.0.31의 원본을 각각 조사했다. 800개 번들을 포함한 직렬화 파일 808개에서 `WearNTear` 독립 프리팹 808종을 찾았다. 모두 원본 네트워크 프리팹 목록에 직접 등록돼 있다. 망치 테이블 398개 중 396개가 여기에 속하고, 412종은 테이블 밖에 있다. 별도로 장소·방 등 340개 프리팹 안에 배치된 `WearNTear` 38,840건을 확인했다. 이 건수는 반복 배치도 센다. 1.0.31의 자연 배치 원본 38,840건과 생성자가 없는 독립 원본 808종은 모두 플레이어 설치 조건에서 제외됐다.

원본 프리팹에 유효한 ZDO·생성자를 주고 건조·온전 상태로 시험했을 때 바닐라 후보는 **135 → 143종**이다. 망치 쪽은 110 → 118종, 망치 밖은 25종이다. 새로 포함한 것은 그라우스텐 계단, 기둥 아치 두 종류, 기둥 받침 네 종류, 45도 아치 지붕이다. 새 경로는 일반 원근 카메라가 충분히 가까울 때만 원본 근거리 렌더러를 숨긴다. 화면 전환 경계·원거리·직교 카메라에서는 각 원본 LODGroup이 표시를 결정한다. 저해상도 메시를 읽거나 수정할 필요가 없다. 노이즈 재질을 쓰는 잿빛나무·어두운 목재, 대장간 확장물은 원본 이미지의 내부 색상 차이를 재현해 제외했다.

`inventest` 프로필의 HarnessPrefabs 1.1.7 생성 목록 중 Valheim 섹션만 대조했다. 망치 밖 412종 중 관리자 전용 189종, 공개 70종, 해당 목록에 없는 원본은 153종이다. 설치 디렉터리에 다른 모드가 추가한 목록은 집계에서 제외했다. 실제 `PrefabBuildManager.EnsurePiece`를 거친 관리자 조각은 건조·저장된 설치자 조건에서 27 → 28종이 후보였다. `Ashlands_Arch2`가 추가됐다. Harness가 스냅 포인트를 처리한 뒤 루트에 붙이는 빈 마커만 인정한다. 접근 정책, 조각 등록, 생성자, ZDO, 저장, 충돌체, 파편에는 쓰지 않는다. 프리팹별 결과는 로컬 조사 폴더의 `harness/harness-nonpublic-1.0.31.tsv`와 `harness/vanilla-nonhammer-1.0.31.tsv`에 있다.

실제 1.0.31 로컬 호스트에서 Harness를 함께 로드했다. `Ashlands_Arch2`는 플레이어 설치 12개가 병합됐고 생성자가 0인 대조군 12개는 원형을 유지했다. 최종 Debug DLL `A9203623`에서 그라우스텐 아치 지붕은 설치한 12개 모두 가까이서 병합됐다. 같은 장면에서 그라우스텐 계단과 중형 기둥 받침은 건조해도 근거리 렌더러에 재질 속성 블록이 남아 12개씩 모두 원본으로 그렸다. 속성 블록을 비우는 보정은 적용하지 않았다.

최종 DLL로 Unity Editor에서 두 게임 버전의 원본 프리팹 11종씩을 GPU로 비교했다. 카메라 264표본에서 실루엣 차이는 0픽셀, RGB 채널 차이는 최대 8/255였으며 마지막 Off의 모든 이미지가 첫 Off와 일치했다. 별도로 단일 LOD의 계단에 노이즈 재질을 주입한 대조군도 두 버전 모두 원본 렌더러를 유지했다. 합성 회귀 시험은 `BATCH_MANAGER_PASS 99`와 `ROOF_COVERAGE_PASS`를 기록했다.

2,352피스씩 실제 배치·저장한 두 장면을 960×540 고정 게임 카메라로 단계당 900프레임씩 측정했다. 아래 값은 Off → On → Off 순서다. `EC996EB9` 검증 빌드를 사용했고 이후 새 단일 단계 경로에도 같은 노이즈 재질 제외 규칙을 적용했다.

| 장면 | 평균 프레임 ms | p95 ms | p99 ms | 전체 드로콜/프레임 |
| --- | --- | --- | --- | --- |
| Repeat | 6.20 / 4.91 / 8.08 | 8.27 / 10.94 / 13.27 | 9.75 / 26.27 / 22.58 | 507 / 608 / 530 |
| Mixed | 4.62 / 3.09 / 4.33 | 6.59 / 4.96 / 5.77 | 8.49 / 6.83 / 6.94 | 468 / 732 / 468 |

On에서 관리 중인 원본/대체 렌더러는 Repeat 10,976/152, Mixed 5,808/200이었다. 마지막 Off에서 양쪽 모두 숨겨진 원본은 0이었다. Mixed의 평균과 꼬리 지연은 개선됐으나 두 장면 모두 전체 드로콜은 증가했고 Repeat의 p99는 가장 높았다. GPU 프레임 시간은 얻지 못했다. 이 측정 당시에는 병합 기본값을 Off로 유지했다. 프로파일링은 한 프레임에 원본 게임 카메라를 RenderTexture로 한 번 그렸으며 일상 플레이의 화면 표시 지연까지 재현하지는 않았다.

Homestead는 미리보기 점무늬에 조각별 UV4 오프셋을 전달한다. 실제 건축물의 `Custom/Piece`에는 눈·습기, 표면 세부, 조명·그림자 패스가 있다. 대장간 확장물의 원본 재질 노이즈를 0으로 바꾼 실험에서 색상 차이가 거의 사라졌으나, 이는 원본 재질을 유지할 때의 검증 결과와 다르다. 이번 변경은 게임 원본 셰이더를 사용한다.

로컬 원자료는 `C:\Users\blizz\Documents\Codex\2026-11-27\Blasted-vanilla-WearNTear`에 있다. `full31/all-wear.tsv`는 원본 식별자와 부모 경로, `runtime/`은 실제 게임 로그와 실행 조건을 담고 있다. GPU 이미지·카메라 거리별 차이는 `C:\Users\blizz\.codex\references\valheim\integrations\building-rendering\vanilla-wear-20261127\pixels`에 있다. 전용 서버, 원격 클라이언트, Vulkan은 이번 실측 범위 밖이다.

## 다음 세션에서 처음 확인할 것

1. 위 디렉터리에서 `git status --short --branch`, `git rev-parse HEAD`를 실행한다. 인계 시점은 **로컬 `master` / `23f22c4`**, 추적 브랜치 `origin/main`보다 3커밋 앞이었다. 병합의 핵심 C# 파일 5개와 `tests/BuildingRendering/`는 **미추적**, 플러그인 진입점·눈 재질·README에는 미커밋 변경이 있다. `git diff`만 읽으면 구현 대부분을 놓친다. 같은 체크아웃에는 지형·눈 재생성 등 별도 작업도 있다.
2. 보관된 `Thunderstore/BlastedSwimmingTarredBugFix-1.2.6.zip`에는 월드 병합 타입이 없다. 개발 DLL도 버전 표시는 `1.2.6`이므로 실제 파일 경로와 SHA-256을 대조한다. 인계 시점의 `bin/Debug/netstandard2.1/BlastedSwimmingTarredBugFix.dll`과 Steam 기본 설치 DLL은 동일했다. 해시는 `4141E8666654F6E49DF726067ECBCE9D3E0B3C9CF19A6988AA425D1CA79A0C47`이다. 이 해시는 현재의 모든 미커밋 소스를 빌드했다는 증거가 아니다.
3. **실제 로드된 Gale 프로필을 확인한다.** 11월 26일 인계 당시에는 `inventest` 로그가 Valheim 1.0.31을 기록했지만 Blasted 로드 행은 없었고, 구 설정 파일에 병합 On 및 debug true가 남아 있었다. 이후 게임 검증에는 별도 빌드와 저장 사본도 사용했다. 새로 측정할 때는 해당 프로필의 DLL 해시와 BepInEx 로그의 게임·모드 로드 행을 확인한다.

## 구현 지도

| 파일·심볼 | 소유하는 동작 |
| --- | --- |
| [LiquidStuckFixPlugin.Start](../LiquidStuckFixPlugin.cs) | 그래픽 클라이언트와 로컬 호스트에서 병합 관리자를 생성하고 로컬 렌더링 설정을 등록한다. 데디케이트·Null 그래픽 장치에서는 이 모듈을 건너뛴다. |
| [BuildingBatchRenderer](../BuildingBatchRenderer.cs) | `StartSession`이 경쟁 모드를 확인하고 훅을 설치한 뒤 기존 `WearNTear` 목록을 큐에 넣는다. `Frame → AdvanceBuild → Build → BuildChunk`가 추적·복구·재구축을 수행하고, `StopSession`이 원본 복원과 훅 정리를 맡는다. |
| [BuildingRenderSelection](../BuildingRenderSelection.cs) | `UntrackableReason`은 현재 월드에 등록된 `ZNetView`, 정적인 `WearNTear` 및 상위 이동체·LOD를 확인한다. `Collect`가 실제 LOD 멤버와 활성 모델을 조사한다. `MatchingPrefabSlots`와 `GetPoleBodyMaterial`에 원본 프리팹 대조가 있다. |
| [BuildingMaterialOverrides](../BuildingMaterialOverrides.cs) | 관찰한 MaterialMan 쓰기를 확인하고 병합 본체의 정확한 눈 값과 UV를 관리한다. |
| [BuildingRenderGroup](../BuildingRenderGroup.cs) | LOD 단계·재질별 서브메시를 합치고 교체 렌더러를 만든다. `Activate`가 원본에 `forceRenderingOff`를 설정하고, `Dispose`가 원본을 복원하고 생성 메시·프록시를 해제한다. |
| [BuildingBatchBenchmark](../BuildingBatchBenchmark.cs) · [BuildingBatchSurvey](../BuildingBatchSurvey.cs) · [BuildingFrameWindow](../BuildingFrameWindow.cs) | 벤치마크가 원본 상태에서 후보와 제외 사유를 조사한 뒤 세 단계를 진행한다. 각 단계는 300프레임 측정 구간 세 개로 구성된다. |

**지켜야 할 동작**

- 셀 크기는 **16 × 8 × 16 m**다. 셀 안에서 같은 조건의 근거리 렌더러 슬롯이 8개 이상이면 정점 예산에 맞춰 청크를 나눈다. 분할 후에는 근거리 원본 재질 슬롯보다 대체 렌더러가 적은 청크만 사용한다. 인스턴싱 때문에 이 조건만으로 전체 장면의 드로콜 감소를 보장할 수 없다. 이때 8슬롯 미만으로 분할된 LOD 청크는 근거리 밖에서 개별 원본으로 돌아간다. 정점 예산은 65,535이고, 모든 단계에서 소스 정점을 서브메시마다 계산한다. 셀 안에서도 수집, LOD·소스 검사, 대체 메시와 파편 가시성 준비 사이마다 프레임의 약 2 ms 작업 예산을 확인한다. 메시 하나의 CombineMeshes·업로드와 그룹 하나의 마지막 상태 확인·교체는 동기 실행한다. 원본 슬롯 검사와 LOD 배치 검사는 각각 프레임당 최대 256개와 8개로 나눈다.
- 단순 정적 메시, 지원되는 1·2단계 LOD, 동일 재질의 서브메시를 처리한다. 크로스페이드, 움직이는 구조, 처리할 수 없는 재질 오버라이드는 원본 경로로 돌린다. 공유 LOD 기준점 때문에 인접 조각의 전환 거리가 달라질 수 있다. 프리팹 개수보다 **실제로 병합 후 줄어든 렌더러와 전환 시 보이는 차이**를 본다. [선별 범위와 알려진 시각 차이](../README.md#building-mesh-merging)
- 혼합 LOD는 게임이 선택한 활성 본체만 근거리에서 병합하며, 눈 덮개와 비 이펙트는 원본 LOD가 담당한다. `wood_floor`는 병합이 켜지면 근거리 본체를 병합할 수 있다. `wood_pole_log_4`는 원본 프리팹·메시·`logwall` 재질을 검증한 뒤 본체 메시 두 종류를 각각 묶는 제한적 예외다.
- Harmony 대상은 `WearNTear.Start/OnDestroy`, `UpdateWear(float)`, `UpdateSnowVisual()`, `SetHealthVisual(float,bool)`, `RPC_CreateFragments(long)`, `Destructible.CreateFragments(GameObject,bool)`, `MaterialMan.PropertyContainer.UpdateBlock()`이다. 손상 표시 전후의 `__state`, 파편 생성 전 복원, 프로퍼티 블록을 실제로 적용한 렌더러의 무효화 시점이 중요하다. 월드 전환·Off·실패·플러그인 종료 때 원본이 다시 보이고 생성 메시가 해제돼야 한다. 이 기능의 런타임 책임은 클라이언트 시각 상태이며 소유권·저장·RPC 데이터는 게임이 관리한다.
- 현재는 경쟁 플러그인의 **설치된 GUID**로 병합을 양보한다. KG BatchRenderer, FiresEasyBakeMeshes, ValheimCommunityPatch 등이 대상이고 목록은 `BuildingBatchRenderer.OtherOwners`에 있다. 상대 옵션을 끈 프로필도 같은 조건이 적용된다. 벤치마크가 시작되지 않으면 BepInEx 로그에서 취소 사유와 경쟁 모드 이름을 확인한다.

## 비교 모드에서 참고할 구현

| 확인 대상 | 실제로 하는 일 | Blasted에서 참고할 점 |
| --- | --- | --- |
| **KG BatchRenderer 1.4.0** · `kg.BatchRenderer` | `ZNetScene_Awake_Patch.Postfix`가 프리팹에서 대표 메시·재질을 고른다. `BatchManager.DoRegister`가 프리팹 ID와 32 m XZ 셀별로 변환을 저장하고, `Drawer.LateUpdate → BatchManager.Draw`가 `Graphics.RenderMeshInstanced`로 호출당 최대 1,023개를 그린다. 등록 대상의 원본 렌더러를 끄고 건강 표시 갱신을 생략하는 경로도 있다. | 같은 메시가 대량 반복되는 기지의 비교군이다. Blasted의 다중 재질·LOD·손상 표시를 유지하는 비용과 분리해서 측정한다. GPU 인스턴싱을 다시 제품 옵션으로 넣기로 결정한 적은 없다. |
| **FiresEasyBakeMeshes 1.2.442** · `com.Fire.FiresEasyBakeMeshes` | `MeshBaker.CollectContributions`가 근·원거리 LOD를 수집하고, `AppendContributions → GroupContributions → BuildTierBatches`에서 재질·렌더 상태·서브메시 단위로 실제 메시를 합친다. 인스턴싱 경로도 별도로 있다. `EasyBakeSuppressedVisuals.RestoreVisuals`가 원본 렌더러·LOD 상태를 복원한다. | 다중 재질·LOD 수집과 원본 복원 경계를 비교한다. 선택적 원본 오브젝트 생성 생략이나 대체 콜라이더는 적용 범위가 더 넓다. 그 모드 전체의 성능을 메시 병합 단독 효과로 계산하지 않는다. |
| **ValheimCommunityPatch 0.46.0** · `MidnightsFX.ValheimCommunityPatch` | 대형 건축 지역 성능 개선 문구에 대응하는 패치는 **Fix Building Renderer Overhead**다. `Building Render Batching`은 클라이언트 기본 On. `WearNTear.Awake`에서 후보를 큐에 넣고 16 m 셀의 메시 데이터를 워커에서 조립한 뒤 메인 스레드에서 교체한다. 강조·제거된 조각의 인덱스 범위를 먼저 비우고 셀 재구축을 뒤로 미룰 수 있다. | **셀 재구축 순간의 끊김이 측정될 때** 비교할 설계다. LOD 전환값의 중앙값 근사와 눈 8단계는 별도 시각 정책이다. 해당 변경 기록은 일반화할 FPS 향상률을 제시하지 않는다. |

**확인한 근거** · KG와 Fires는 예전 `lootttt` 설치 경로 대신 아래 Gale 캐시 DLL을 정적으로 확인했다. 두 모드의 현재 버전 전체나 같은 장면의 실측 성능으로 해석하지 않는다.

- 캐시 기준 폴더는 `C:\Users\blizz\AppData\Roaming\com.kesomannen.gale\cache`다. KG는 `KG-BatchRenderer/1.4.0/BepInEx/plugins/KG-BatchRenderer/BatchRenderer.dll`이며 SHA-256은 `2E47C81CFE2648F5B55545E565AD46BD75D68A58F206C2505B3E900592BFB906`이다. [기존 KG 분석](../../OverallPerformance/refer/mods/BatchRenderer.md)
- Fires는 `incompletionists-FiresEasyBakeMeshes/1.2.442/BepInEx/plugins/incompletionists-FiresEasyBakeMeshes/FiresEasyBakeMeshes/FiresEasyBakeMeshes.dll`이며 SHA-256은 `953110E51C9EF6CDDE1A36E94588FBEE645DCF5C9FC0BD2F57263B5A27002E90`이다. OverallPerformance의 [기존 Fires 분석](../../OverallPerformance/refer/mods/FiresEasyBakeMeshes.md)은 1.2.159 기준이므로 세부 비교는 위 DLL에서 시작한다.
- VCP는 0.46.0의 upstream 커밋 `8a38cb22`로 고정해 확인했다. [0.46.0 변경 기록](https://github.com/MidnightsFX/Valheim-Community-Patch/blob/8a38cb2220a07fb1f57f0bbc46c6f51904ce4dff/ValheimCommunityPatch/Package/CHANGELOG.md#L3-L13) · [진입점과 설정](https://github.com/MidnightsFX/Valheim-Community-Patch/blob/8a38cb2220a07fb1f57f0bbc46c6f51904ce4dff/ValheimCommunityPatch/Patches/Performance/PieceRenderBatchPatch.cs) · [셀 병합과 교체](https://github.com/MidnightsFX/Valheim-Community-Patch/blob/8a38cb2220a07fb1f57f0bbc46c6f51904ce4dff/ValheimCommunityPatch/Common/PieceMerge.cs) · [후보 선별](https://github.com/MidnightsFX/Valheim-Community-Patch/blob/8a38cb2220a07fb1f57f0bbc46c6f51904ce4dff/ValheimCommunityPatch/Common/PieceRenderTemplate.cs)

## Homestead와 함께 쓸 때

Homestead `1.3.8` (`cef523c`)은 `Plan Preview Mesh Merge`가 기본 On이다. 건축·상점 미리보기의 **복사한 렌더러**를 소유한다. 재료가 채워진 조각은 원본 재질로, 미충족 조각은 Custom 점무늬 셰이더로 표현한다. 셰이더를 사용할 수 없으면 반투명 재질로 돌아간다. `Preview Ghost Alpha` 기본값은 0.8이고 상점·제작대 미리보기의 색은 흰색·알파 1이다. 제작대의 알파 고정은 제작대까지 상점 병합 경로를 탄다는 뜻이 아니다. [미리보기 생성](../../Homestead/ZoneBlueprintVisuals.cs) · [렌더러와 재질 소유권](../../Homestead/ZoneBlueprintPlanPreview.cs) · [1.3.8 변경 기록](../../Homestead/Thunderstore/CHANGELOG.md)

미리보기에는 실제 건물의 `WearNTear`·`ZNetView`가 복사되지 않는다. 청사진을 **건축 확정**하면 Homestead가 ZDO와 실제 프리팹을 생성하고, 이때부터 Blasted가 일반 건축물과 같은 기준으로 선별한다. 단계 전환 API나 공용 셰이더는 필요하지 않다. 상자 앞에서 보이는 청사진을 벤치마크하면 Homestead를 측정하게 된다. Blasted 검증은 확정된 건물에서 진행한다. [건축 확정 경로](../../Homestead/ZoneBlueprintCommands.cs) · [월드 대상 조건](../BuildingRenderSelection.cs)

## 재현 절차와 합격 기준

1. **빌드와 로드.** 새 세션에서 현재 소스를 변경·검증할 때 Blasted 루트에서 `dotnet build BlastedSwimmingTarredBugFix.sln -c Debug -p:DeployToGame=true`를 사용한다. 최종 DLL은 `bin/Debug/netstandard2.1/BlastedSwimmingTarredBugFix.dll`이다. 자동 복사 대상은 Steam의 `Valheim/BepInEx/plugins`다. Gale로 측정하면 선택한 프로필에서 로드하는 DLL과 SHA-256이 일치하는지 확인하고 게임을 재시작한다. 로그 위치는 `C:\Users\blizz\AppData\Roaming\com.kesomannen.gale\valheim\profiles\inventest\BepInEx\LogOutput.log`다.
2. **장면.** 청사진은 `C:\Users\blizz\AppData\LocalLow\IronGate\Valheim\Homestead\Blueprints`에 있다. `Blasted_Load_Repeat_2352.blueprint`와 `Blasted_Load_Mixed_2352.blueprint`는 각 2,352피스다. `Blasted_BatchScan_Roof48.blueprint`와 `Blasted_BatchScan_116.blueprint`는 빠른 대상·제외 확인용이다. 독립 모드 비교 시 같은 월드 저장 사본·설치 위치·카메라·그래픽 옵션·날씨를 사용한다.
3. **측정.** 확정된 기지가 보이는 위치에서 `[Client rendering] Building render benchmark`를 체크한다. 월드 진입 전에 `true`로 설정하면 월드와 로컬 플레이어가 준비됐을 때 시작한다. 설정 창과 콘솔을 닫고 같은 시점에서 게임 창의 포커스를 유지한다. 로그에서 `blasted_batchbench survey`로 후보·제외 사유를 찾고, Off → On → Off 각 900프레임이 완료되면 `blasted_batchbench summary` 세 줄을 읽는다. 평균·p95·p99 프레임타임, `drawnSlots/frame`(병합된 원본 슬롯), `nativeBatchRenderers/frame`(대체 렌더러), `sceneDraws(avg/median)`(카운터가 제공되는 경우 장면 전체 드로콜)을 같은 단계끼리 비교한다. 측정 도중 체크를 해제하면 중단된다. 완료하거나 중단할 때 체크박스는 `false`가 되고, 측정 중 바꾼 값까지 반영해 현재 `Building render mode`로 돌아간다.
4. **시각·수명주기.** 근·중·원거리 LOD, 실내외 이동, 망치 강조, 비·눈, 손상→수리, 파괴 파편, 셀 언로드→재진입, On→Off 후 원본 복원을 비교한다. 모드 프리팹의 보조 재질 슬롯이나 LOD 구성이 다를 때도 누락·이중 렌더링이 없어야 한다. 경쟁 모드를 설치한 프로필에서는 Blasted가 양보하고 원본에 손대지 않는지도 확인한다.
5. **격리 검사.** [BuildingRendering 실행 절차](../tests/BuildingRendering/README.md)에 따라 그래픽이 켜진 Unity Editor에서 `RoofCoverage.Run`, `BatchManagerFixture.Run`을 별도 프로세스로 실행한다. 보관 기준은 Unity `6000.0.61f1`과 Valheim 1.0.30 Windows 클라이언트 원본 `C:\Users\blizz\.codex\references\valheim\snapshots\client-b26870846-windows-x64-20261125T102540Z\original\valheim_Data\Managed`다. 버전·역할 근거는 `C:\Users\blizz\.codex\references\valheim\INDEX.md`부터 확인한다.

**이미 있는 증거** · 아래는 과거 실행 기록이며, 이 문서 작성 시 빌드·게임·FPS 측정을 새로 수행하지 않았다.

- `%LOCALAPPDATA%\Temp\BlastedSlotTest-1795616820771\pole-final-visual.log`에 `ROOF_COVERAGE_PASS`, 같은 폴더의 `pole-final-manager.log`에 `BATCH_MANAGER_PASS 95`가 있다. 기하·상태 복원 검사다. 새 빌드의 게임 프레임타임은 별도로 측정한다.
- `%LOCALAPPDATA%\Temp\BlastedCandidates-1795615938826\`의 `pixels.tsv`, `pixels-nonoise.tsv`, `pole-model.tsv`에서 원본과 강제 병합 화면을 비교했다. RGB 채널 차이가 8/255를 넘은 픽셀은 `wood_pole_log_4`에서 773/26,266, `stone_wall_2x1` 근거리에서 9,027/31,461이었다. 실험 재질에서 `_ValueNoise=0`일 때 같은 기준의 차이는 두 경우 모두 0이었다. 모델별 분리만으로 재질 노이즈 차이가 없어지지는 않는다.
- 같은 임시 폴더의 `Assets/Editor/CandidateProbe.cs`는 `BLASTED_ASSET_ROOT` 아래 원본 `StreamingAssets/SoftRef/Bundles`에서 건축 번들과 의존 번들을 로드한 뒤 `_hammerpiecetable.prefab → PieceTable.m_pieces`로 실제 프리팹·LOD를 조회한다. 당시 건축 번들 이름은 `c4210710`이었다. 새 버전은 해당 스냅샷에서 다시 식별한다. 과거 검사의 재현 기준은 이 원본 입력과 스크립트이며 `Documents/vunity` 아래 특정 프로젝트를 가정할 필요가 없다. 임시 파일이 정리된 경우 저장소의 테스트 절차부터 사용한다.

## 다음 개발 순서

1. **현재 빌드의 기준값부터 확보한다.** 실제 로드 버전과 두 2,352피스 기지에서 얻은 세 단계의 요약을 기록한다. On 단계의 `coverage`·`drawnSlots/frame`로 실제 병합 여부를 함께 확인한다.
2. **후보 확대와 셀 갱신 최적화를 따로 검증한다.** 누락된 후보는 `blasted_batchbench survey` 로그의 제외 사유와 원본 프리팹부터 살핀다. 셀 재빌드가 병목이면 VCP의 개별 조각 제거와 지연 재빌드를 비교한다.
3. **Standalone을 선택하면 월드 렌더러·조사·측정을 함께 옮긴다.** Blasted 전체는 `ConfigSync.ModRequired=true`를 사용하고, 병합은 클라이언트 로컬이다. 당시 독립판 제안에서는 두 설정을 모두 `false`로 시작하도록 했다. 기존 실험 DLL과 함께 로드될 때는 한 구현만 원본을 숨겨야 한다. 설치 GUID만으로 차단하면 병합 기능이 없는 정식 1.2.6도 차단될 수 있다.
4. **눈 재질 연동을 별도로 검증한다.** 현재 병합기는 `UpdateSnowVisual`에 설치한 정확한 Harmony postfix 객체를 `PieceSnowMaterialOptimization.MeshWeatherObserver`에 전달한다. Blasted는 이 객체만 예외로 허용한다. 독립화 초기에는 독립판의 훅을 외부 훅으로 보고 Blasted의 중복 눈 재질 쓰기 생략만 게임 원본 경로로 되돌리는 방안이 가장 단순하다. Blasted 단독·독립판 단독·함께 설치한 경우의 눈 전환/원복을 확인하고, 실제 비용이 드러날 때만 좁은 선택 연동을 고려한다. [눈 재질 최적화](../PieceSnowMaterialOptimization.cs) · [Harmony 훅 판정](../HarmonyPatchCompatibility.cs)
