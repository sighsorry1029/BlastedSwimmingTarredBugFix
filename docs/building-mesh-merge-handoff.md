# Blasted 월드 건축물 메시 병합 개발 인계

2026-11-26 · 작업 위치 `C:\Users\blizz\RiderProjects\BlastedSwimmingTarredBugFix`

목표는 대형 기지에서 **이미 월드에 지어진 건축물**을 클라이언트가 그리는 비용을 줄이는 것이다. 현재 구현은 선별한 원본 렌더러를 셀별 병합 메시로 교체한다. 사용자에게 제시한 배포 권고는 **개발과 비교 측정은 Blasted에서 계속하고, 정식 배포 대상으로 결정하면 클라이언트 전용 standalone으로 분리**하는 것이다. 분리는 아직 결정·구현되지 않았다. Homestead는 청사진 미리보기를 계속 담당한다.

## 외부 모드가 건축 재질을 교체할 때

외부 모드는 Blasted의 공개 API `BuildingRenderCompatibility.RegisterMaterialModifier(Type)`로 건축물 루트에 붙는 자기 컴포넌트의 정확한 타입을 등록할 수 있다. 이 타입은 원본 렌더러가 숨겨져도 동작해야 한다. 파생 타입, 자식에 붙은 컴포넌트, 같은 부재의 다른 스크립트에는 등록이 적용되지 않는다. 메시·셰이더·LOD 등 기존 병합 조건도 각각 검사한다.

NoSnowyBiome는 클라이언트 초기화 시 이 API가 있으면 `ConditionalSnowSuppressor`를 등록한다. 재질 교체·복원이나 재질 사본 해제 직전에, 영향을 받는 하위 트리를 소유한 컴포넌트로 `BeforeMaterialsChange(Component)`를 한 번 호출한다. Blasted가 관련 그룹을 즉시 원복하고 진행 중인 셀 빌드를 취소한 뒤, NoSnowyBiome가 같은 메인 스레드 호출에서 재질 쓰기를 마친다. 다음 빌드는 실제 렌더러의 현재 재질을 사용한다. 플러그인 종료 시에는 원래 재질을 복원한 다음 등록 핸들을 해제한다. 변경 사이에 렌더링하거나 다음 프레임으로 넘기는 모드, 원본 메시·가시성·LOD까지 직접 제어하는 모드에는 이 계약을 적용하지 않는다.

Valheim 1.0.31 로컬 호스트에서 바닥·통나무 기둥·초가 지붕 각 2,352개로 검증했다. 같은 셀에 눈 억제 대상과 비대상을 함께 배치해 병합 메시가 양쪽의 재질과 인덱스를 보존하는지 검사했다. 병합 중인 바닥의 억제 컴포넌트를 끄자 같은 프레임에 원본 렌더러가 다시 표시되고 눈 재질이 복원됐다. [시점별 측정·손상·수리·파괴 및 버전 조합별 결과](C:/Users/blizz/Documents/Codex/2026-12-01/Blasted-NoSnowyBiome-interop/results.md)

## 1.0.31 밀집 지붕의 근접 렌더링

`wood_roof_icorner_67`은 온전하고 마른 원본에서 독립 목재 8개를 확인한다. 같은 병합 그룹에 이 목재가 512개를 초과할 때 첫 카메라 가시화 뒤에도 근접 병합을 유지한다. 하나의 32m 그룹이 원본 표시와 파괴 시 원복을 담당하고, Unity는 그 안에서 16m 구간별로 묶은 메시의 경계로 컬링한다. 초가의 근·원거리 표면은 원래 LOD에 남는다. 손상·파편·눈과 외부 재질 변경 시 원본을 복구하고, 눈이 그친 뒤에는 기존 회복 검사에서 마른 지붕을 다시 판정한다.

Valheim 1.0.31, RTX 5070, 2560×1440에서 같은 반복 기지 2,352개를 빌드마다 두 차례 Off → On → Off로 측정했다. 근접에서 기존 DLL은 212.7→208.9 FPS, 최종 DLL은 227.4→256.0 FPS였다. 최종 DLL의 근접 P95는 5.67→5.48ms, 이탈 P95는 7.26→7.32ms였다. DLL별로 양옆 Off 시간을 보정한 뒤 비교하면 이번 패치의 근접 이득은 프레임당 0.58ms, P95 0.39ms였다. 같은 방식으로 계산한 접근·이탈·외부에서는 평균 시간과 P95의 추가 이득이 재현되지 않았다. 혼합 기지의 지붕 모서리 196개는 근접에서 기존처럼 원본으로 남았다. 다크우드 지붕 12종은 원본 LOD를 유지한다. [장면·회차별 원시 측정과 집계](C:/Users/blizz/Documents/Codex/2026-11-30/Blasted-targeted-structures-1796029803391/perf/results.md) · [다크우드 직접 제출 비교](C:/Users/blizz/Documents/Codex/2026-11-30/Blasted-repeat-near-vcp-attribution-1796027827611/roof-matrices/results.md)

같은 프로세스의 고정 근접 카메라에서 기존 근접 정책과 후보를 교대로 네 쌍 비교했다. 16m 메시 후보는 네 쌍 모두 평균 프레임 시간이 줄었다. P95는 두 쌍에서 증가하고 두 쌍에서 소폭 줄었다. 네 쌍의 평균 변화는 평균 시간 −0.475ms, P95 +0.518ms였다. 32m 메시 후보는 평균 시간 −0.486ms, P95 −0.328ms였다. 16m는 근접 삼각형을 32m 후보의 약 157만에서 최종 약 136만으로 줄였고, 특정 목재를 화면 가득 확대한 비교에서도 원본에 더 가까웠다. 실제 대체된 목재 영역의 RGB 차이 P95는 그 시점에서 34에서 1로 줄었다. [16m 교차 측정](C:/Users/blizz/Documents/Codex/2026-11-30/Blasted-targeted-structures-1796029803391/roof-pairs/paired-Compact.tsv) · [32m 교차 측정](C:/Users/blizz/Documents/Codex/2026-11-30/Blasted-targeted-structures-1796029803391/roof-pairs/paired.tsv) · [근접 화면과 원복](C:/Users/blizz/Documents/Codex/2026-11-30/Blasted-targeted-structures-1796029803391/visual/runs/A/Compact/Repeat/report.md)

## 1.0.31 손상 부재와 원본 렌더링

손상 목재 벽과 흑대리석을 각각 256개 배치한 저장본에서도 분할을 시험했다. 외부 목재 벽 대체 수가 32→96개가 된 후보는 두 회차 모두 외부 평균 프레임 시간이 증가했다. 흑대리석만 긴 축으로 이등분하면 근접 0→128개, 외부 256→256개였고 원래 LOD 기준을 지켰다. 같은 프로세스의 두 근접 비교에서 평균 시간 변화는 −0.014ms와 +0.031ms였고 외부에서는 두 번 모두 약 0.04ms 증가했다. 두 손상 부재 모두 기존 그룹 구성을 유지한다. [거리별 비교와 원본 대체 수](C:/Users/blizz/Documents/Codex/2026-11-30/Blasted-targeted-structures-1796029803391/perf/results.md) · [흑대리석 분할 교차 측정](C:/Users/blizz/Documents/Codex/2026-11-30/Blasted-targeted-structures-1796029803391/marble-pairs/runs/A/Marble/Worn/report.md)

체력 50%의 바닐라 `woodwall`과 `blackmarble_1x1`은 원본 프리팹의 마모 모델·메시·두 LOD·재질이 일치할 때 해당 노이즈 재질을 병합할 수 있다. 가까운 벽과 LOD 전환 경계에서는 개별 부재가 원본 LOD를 선택한다. 다크우드 지붕 자체의 GPU 읽기 지원은 추가하지 않았다.

프록시가 하나도 그리지 않는 셀은 50ms 간격으로 원본 렌더러와 LOD를 나누어 검사한다. 병합으로 전환하기 직전에는 원본 전체를 검사한다. 고정 카메라에서 거리 또는 시야 밖 판정으로 모든 그룹이 원본 상태라면 그룹 순회를 생략한다. 시야 밖 판정은 카메라·위치·LOD 배율·컬링 행렬이 같을 때만 재사용한다. 활성화 예산이 모자랐던 그룹은 다시 시도한다.

병합 중에는 체력에 따른 모델이 갱신된 후 실제 모델을 추적·수집 시 기록해 둔 모델과 비교한다. 건조·온전 상태를 요구하는 그룹이 없으면 Blasted의 날씨 검사도 끝낸다. 게임의 마모 방문 주기와 피해·수리 처리는 그대로 실행한다. [손상 기지·지붕 기지 패치 전후 측정과 검증](C:/Users/blizz/Documents/Codex/2026-11-30/Blasted-native-and-wear-patch/results.md)

## 현재 클라이언트 설정

`[Client rendering]`에서 기본값은 `Building render mode = true`, `Building render benchmark = false`다. 병합 후보는 세 축 모두 32m인 셀 안에서 찾는다. 불투명 건축 재질은 병합 후 색이나 나뭇결이 달라질 수 있다. 읽을 수 있는 두 번째 LOD가 있으면 해당 단계의 실제 메시와 재질을 사용한다. 색상 변화나 혼합 LOD로 거리 검사가 필요한 그룹은 각 부재가 서로 다른 단계로 넘어갈 수 있는 경계에서 원본 표시로 복귀한다. 근거리 메시가 512삼각형 이상이고 원본 경계 상자의 대각선이 12m 이상인 그룹은 카메라와 경계 상자 사이 거리가 8m 이내가 되면 원본으로 복귀한다. 같은 카메라가 다시 10m 밖으로 나가면 병합을 재개할 수 있다. 설정을 끄면 원본 표시로 돌아간다.

`Building render benchmark`는 한 번의 Off → On → Off 비교를 요청한다. 로그의 `gpuMs(avg/p95)`와 `gpuSamples`는 Unity가 제공한 양수 GPU 프레임 시간의 집계와 표본 수다. 표본이 없으면 `unavailable`을 기록한다. `drawnSlots/frame`은 병합 그룹이 숨긴 원본 렌더러 슬롯 수로 두 LOD를 소유하면 양쪽 슬롯을 포함한다. 장면의 드로콜은 `sceneDraws`로 확인한다. 조작과 로그 판독은 아래 [재현 절차](#재현-절차와-합격-기준)에 있다. 날짜와 빌드 해시가 붙은 아래 기록은 당시 빌드에서 측정한 결과다.

원본 슬롯이 1,024개를 넘으면 최근 프레임 시간을 기준으로 검사량을 분산한다. 전체 순회 목표는 0.25초이며 프레임당 32~256슬롯 범위에서 조정한다. 근접 거리 때문에 원본을 표시하는 그룹은 백그라운드 검사 간격이 더 길다. 병합을 다시 표시하기 직전에는 모든 소스와 원본 LOD 배열을 검증한다. 큰 장면은 한 프레임의 모든 카메라가 재활성화 예산 256슬롯을 공유한다. 그룹 하나가 예산보다 크면 새 예산에서 그 그룹만 한 번에 검증한다. 차례를 기다리는 동안 원본을 그리고, 원본 복귀에는 예산을 적용하지 않는다. 체력·파괴·MaterialMan 이벤트는 순회 시점을 기다리지 않고 해당 그룹을 해제한다.

## 2026-11-30 보조 카메라의 원본 복귀와 시야 밖 그룹

그룹 하나의 원본 슬롯을 연속 검사할 때는 마지막으로 확인한 원본 LOD 소유자와 메시의 서브메시 수를 재사용한다. 각 슬롯의 실제 메시 참조, 재질, 변환과 속성 블록은 계속 읽는다. 검사 루프를 벗어나면 읽은 값은 폐기한다. 같은 프레임 안에서도 카메라가 그룹을 다시 병합할 때는 원본 LOD 배열과 현재 메시를 새로 검사한다. `BatchManagerFixture`는 두 카메라 호출 사이에 같은 메시의 서브메시 수만 바꿔도 원본 표시가 유지되는지 확인한다.

1.0.31 그래픽 호스트에서 32m 셀 안의 상세 그룹(근거리 경계 대각선 12m 이상, 삼각형 512개 이상)을 긴 축으로 한 번 나누는 시험도 했다. 양쪽에 부재 단위가 8개 이상일 때만 나눴다. 두 회차 평균에서 혼합 기지 외부의 장면 드로콜은 503→556, P95는 5.91→6.02ms가 됐다. 반복 기지 이탈에서도 P95는 6.79→6.98ms였다. 현재 빌드는 기존 그룹 크기를 유지한다.

온전한 다크우드 지붕 12종은 원본 `RoofShingles` 재질의 인스턴싱이 이미 활성화돼 있다. 360개 지붕의 복제 재질에서 이 플래그만 끄고 켜면 외부 드로콜은 964→228, FPS는 431→406이었다. 자연 유적 `CharredRuins1`에서는 점프 트리거가 있는 원본 계단 54개를 시험적으로 허용하자 외부 시점에서 31개가 병합되고 근접 시점에서는 전부 원본으로 돌아갔다. 두 회차 모두 이탈 P95는 줄었으나 접근과 외부 P95가 늘었다. 지붕 재질과 계단 선별 기준은 유지한다.

Valheim 1.0.31에서 체력 50% 비늘 벽·철제 바닥 각 256개를 놓고 카메라를 이탈시켰다. 23.39m에서 `SkyAlphaCamera`의 깊이 렌더링 한 번이 배경을 포함해 7,860개 원본 슬롯을 복귀시켰다(0.90ms). 이후 주 카메라는 같은 그룹 중 7,796슬롯을 재활성화하는 데 13프레임에 걸쳐 총 9.70ms를 썼고, 이 중 9.38ms가 소스 검증이었다. 저속 이탈에서는 실시간 반사 프로브도 배경 그룹을 복귀시켰다. 두 보조 카메라의 호출 시점은 이동할 때마다 달랐다.

원본 표시 중인 그룹의 전체 렌더러 경계가 지원되는 원근 카메라의 시야 밖이면 그 카메라에서는 원본을 계속 그린다. 시야에 들어오면 기존 LOD·거리·예산·전체 소스 검사를 적용한다. 깊이·반사 카메라는 계속 원본을 사용할 수 있다. 저속 22~30m 구간 2,383프레임에서 주 카메라의 재활성화 비용은 누적 121.29→8.69ms였다. 절감은 대부분 배경 그룹에서 발생했다. [카메라별 전환과 셀 크기별 실제 게임 측정](C:/Users/blizz/Documents/Codex/2026-11-30/Blasted-eligible-camera-cells/results.md)

최종 DLL로 손상 기지의 일반 속도 이탈을 두 독립 실행에서 네 번 비교했다. 전체 이탈에서 앞뒤 Off 대조는 392.4 FPS와 P95 4.55ms, On은 394.9 FPS와 4.50ms였다. 22~30m에서는 각각 395.0 FPS와 4.65ms, 392.4 FPS와 4.62ms였다. 재활성화 비용 절감에 비해 일반 이탈 프레임의 이득은 작고 실행별 차이가 컸다.

셀은 32m 큐브를 유지한다. 두 호스트에서 순서를 뒤집어 16·24·32·48m 큐브를 비교했을 때, 24m는 혼합 기지의 접근·이탈 P95를 각각 4.7%·3.6% 줄였지만 탑 접근 P95는 15.1% 늘었다. 512개 기지의 이탈에서는 32m가 네 크기 중 가장 좋았다. 탑에서 수평 두 축을 32m로 고정한 별도 실험에서는 수직 간격을 8·16m로 줄였을 때 이탈 P95가 각각 8.1%·8.4% 늘었고, 32m에서는 4.6% 줄었다. 각 수치는 해당 On 전후의 Off와 비교한 평균이다.

## 2026-11-30 손상·젖음·적설과 213종 검증 월드

Valheim 1.0.31 로컬 월드 `BlastedPrefab213`에는 213개 구역에 바닐라 표본 5,160개가 있다. 시작 제단 동쪽의 포탈로 첫 구역에 갈 수 있다. 넓게 배치한 월드에서 그룹이 준비돼도 카메라 거리에 따라 원본이 계속 그려질 수 있다. 조밀한 배치에서는 213종 중 건조·온전 205종, 젖음·온전 205종, 건조·젖음 각각 체력 50% 150종, 10% 151종이 원본을 실제로 대체했다. 눈 덮개가 있는 131종을 별도로 적설량 0.6에서 비교하면 127종·88종·87종의 온전·마모·파손 본체가 병합됐다. 눈 덮개 7,995개는 원본으로 그려졌고 모든 상태에서 Off 후 원복됐다. [검증 월드와 설치 안내](C:/Users/blizz/Documents/Codex/2026-11-30/Blasted-world213/World/delivery/README-KO.md) · [검증 결과와 이동 측정](C:/Users/blizz/Documents/Codex/2026-11-30/Blasted-world213/results.md)

원본 렌더러 검사에서는 같은 호출에서 읽은 GameObject와 재질 슬롯을 재사용하고 렌더 상태의 각 값을 직접 비교한다. 5개 실제 프리팹·상태 조합에서 원본 표시와 병합 표시를 번갈아 검사한 결과, 1슬롯당 비용이 931ns에서 812ns로 줄었다. 양쪽 모두 측정 중 관리 힙 할당은 0바이트였다. 강한 정점 색상 노이즈를 사용하는 마모 재질까지 병합하는 실험은 적용을 보류했다. 나무벽·흑대리석 각 256개가 체력 50%인 저장본에서 실제 원거리 교체와 드로콜 감소를 확인했으나, DLL 실행 순서를 뒤집어도 이동 FPS와 P95의 개선이 일관되지 않았다. [검사 비용](C:/Users/blizz/Documents/Codex/2026-11-30/Blasted-world213/ValidateCPU/summary.json) · [마모 재질 실험](C:/Users/blizz/Documents/Codex/2026-11-30/Blasted-world213/Bench/worn-comparison.md)

## 2026-11-30 32m 셀의 고정 시점과 이동 측정

Valheim 1.0.31 로컬 호스트(D3D11, RTX 5070, 2560×1440)에서 탑 1,098개와 혼합 기지 2,352개 부재로 측정했다. Off → On → Off → On → Off에서 각 시점·구간당 900프레임을 기록했다. 인접 Off 대비 평균 FPS 변화는 탑 외부 +4.1%, 탑 근접 −0.2%, 혼합 기지 외부 +4.8%, 혼합 기지 근접 −0.8%였다. 탑 외부의 두 회차는 +9.9%, −1.6%였다.

혼합 기지로 다가갈 때 전체 프레임 P95는 Off 5.46ms → On 8.72ms, 멀어질 때는 5.68ms → 7.37ms였다. 프레임별 재활성화 예산 도입 전후, 같은 이동에서 거리 판정에 쓴 CPU 시간의 최댓값은 9.64ms → 1.70ms로 줄었다. 이동 방향별 On은 한 번씩 측정했다. 게임 내 벤치마크의 GPU 표본은 0개였고, 고정 시점의 카메라 GPU 시간은 별도 실행에서 구간당 D3D11 타임스탬프 900쌍으로 측정했다. [검증 보고서와 원자료](C:/Users/blizz/Documents/Codex/2026-11-29/Blasted-distance-merge-1795962076155/results.md)

### 혼합 기지 이동 P95 재검증

위 이동 수치는 숨긴 창에서 주 카메라를 렌더 텍스처로 수동 렌더링한 값이다. 접근에서 가장 느린 30프레임 모두 원본·병합 전환은 0회였다. 같은 경로를 Unity 단계별로 다시 측정하자 느린 5% 프레임에서 `PostLateUpdate.BatchModeUpdate`가 접근 Off 0.96ms / On 8.32ms, 이탈 Off 0.93ms / On 10.21ms를 차지했다. 같은 기존 DLL을 포커스된 창에서 화면으로 자동 렌더링하면 이 단계는 두 방향 모두 평균 0.001ms 미만이었다. 플레이 중의 이동 P95는 자동 렌더 횟수와 포커스를 확인한 화면 측정에서 비교한다.

최초 병합과 재표시 직전에는 `ValidateAllSources`가 원본 LOD의 상태·배열을 검사한 뒤 모든 렌더러를 같은 호출 안에서 검사한다. 이 경로에서 같은 LOD의 상태를 슬롯마다 다시 읽던 작업을 줄였다. 평상시 분산 검사에서는 슬롯이 속한 원본 LOD 상태도 함께 읽는다. 큰 단일 단계 그룹을 16m 단위로 나누는 별도 실험은 이탈 P95를 줄였지만 접근에서 같은 이득이 없었고 장면 드로콜이 늘었다. [화면 출력 비교 및 검사 비용 원자료](C:/Users/blizz/Documents/Codex/2026-11-30/Blasted-motion-p95-1795965006496/results.md)

자동 화면 렌더링 24,000프레임 대조에서 패치 DLL의 이동 P95는 접근 Off 6.88ms → On 7.21ms, 이탈 Off 6.86ms → On 6.81ms였다. 같은 26개 그룹·5,432슬롯을 한 번에 검사한 시간의 중앙값은 7.66ms에서 6.58ms로 줄었다. 원본 복귀/재개 거리를 8/10m에서 14/16m로 늘린 별도 실험에서는 접근·이탈 모두 P95가 개선되지 않아 8/10m를 유지했다.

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
| [BuildingRenderGroup](../BuildingRenderGroup.cs) | LOD 단계·재질별 서브메시를 합치고 교체 렌더러를 만든다. `SetDrawingProxy`가 원본에 `forceRenderingOff`를 설정하고, `Dispose`가 원본을 복원하고 생성 메시·프록시를 해제한다. |
| [BuildingBatchBenchmark](../BuildingBatchBenchmark.cs) · [BuildingBatchSurvey](../BuildingBatchSurvey.cs) · [BuildingFrameWindow](../BuildingFrameWindow.cs) | 벤치마크가 원본 상태에서 후보와 제외 사유를 조사한 뒤 세 단계를 진행한다. 각 단계는 300프레임 측정 구간 세 개로 구성된다. |

**지켜야 할 동작**

- 셀 크기는 **32 × 32 × 32 m**다. 셀 안에서 같은 조건의 근거리 렌더러 슬롯이 8개 이상이면 정점 예산에 맞춰 청크를 나눈다. 분할 후에는 근거리 원본 재질 슬롯보다 대체 렌더러가 적은 청크만 사용한다. 인스턴싱 때문에 이 조건만으로 전체 장면의 드로콜 감소를 보장할 수 없다. 8슬롯 미만으로 분할된 LOD 청크에도 카메라 거리 검사를 적용한다. 정점 예산은 65,535이고, 모든 단계에서 소스 정점을 서브메시마다 계산한다. 셀 안에서도 수집, LOD·소스 검사, 대체 메시와 파편 가시성 준비 사이마다 프레임의 약 2 ms 작업 예산을 확인한다. 메시 하나의 CombineMeshes·업로드와 그룹 하나의 마지막 상태 확인·교체는 동기 실행한다. 원본 슬롯 검사와 LOD 배치 검사는 각각 프레임당 최대 256개와 8개로 나눈다.
- 단순 정적 메시, 지원되는 1·2단계 LOD, 동일 재질의 서브메시를 처리한다. 크로스페이드, 움직이는 구조, 처리할 수 없는 재질 오버라이드는 원본 경로로 돌린다. 공유 LOD 기준점 때문에 인접 조각의 전환 거리가 달라질 수 있다. 프리팹 개수보다 **실제로 병합 후 줄어든 렌더러와 전환 시 보이는 차이**를 본다. [선별 범위와 알려진 시각 차이](../README.md#building-mesh-merging)
- 혼합 LOD는 게임이 선택한 활성 본체를 병합하고 눈 덮개와 비 이펙트는 원본 LOD가 담당한다. `wood_floor`는 모든 부재가 공통 원거리 구간에 있으면 원본 LOD1 바닥 메시를 병합해 그린다. `wood_pole_log_4`는 원본 프리팹·메시·`logwall` 재질을 검증한 뒤 본체 메시 두 종류를 각각 묶는 제한적 예외다.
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
