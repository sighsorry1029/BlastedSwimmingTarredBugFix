# 지형 갱신 구현과 폐기된 전용 서버 정리 기록

2026-11-07. [후보 검토](runtime-candidates-review.md)의 첫 단계만 구현했다. Blasted 버전은 1.2.6을 유지한다. 원본 Valheim 1.0.21 클라이언트 b26249040·전용 서버 b26266951과 설치된 HarmonyX 2.9.0 기준이다.

**후속 사용자 요청으로 전용 서버 정리 유예를 제거했다.** `DedicatedResourceCleanup`과 `ResourceCleanupMaxDelayMinutes` 설정, 주기 정리 패치·메모리 확인·대기 상태와 관련 실행 테스트 소스를 제거했으며 바닐라 자원 정리 시점을 그대로 따른다. Heightmap·눈 최적화는 유지한다. 아래 전용 서버 정리 설명과 빌드 해시·검증 수치는 제거 전 단계의 기록이다.

## 현재 적용 범위

| 기능 | 적용 방식 | 범위 |
| --- | --- | --- |
| `HeightmapRebuildLookup` | 계약 검증 통과 시 자동 적용 | 재빌드 대기 여부를 원본 목록의 단일 순회로 확인. |
| `UnchangedSnowRebuild` | 계약 검증 통과 시 자동 적용 | 정확한 무변경이 입증된 북부 눈 작업의 주 타일 재빌드 요청만 생략. |

후속 설정 정리로 두 기능의 개별 옵션을 제거했다. 기존 cfg의 `[Runtime optimizations]` 아래에 `HeightmapRebuildLookup` 또는 `UnchangedSnowRebuild` 항목이 남아 있어도 더 이상 바인딩하거나 읽지 않으며 동작에 영향을 주지 않는다. 아래 검증 수치·빌드 해시와 제거된 전용 서버 정리 설명은 당시 구현의 기록으로 보존한다.

CommunityPatch/NPS/ontrigger 설치는 필요 없다. 이번에는 Heightmap 영속 인덱스, 지면 raycast 대체, 눈 저장 지연·묶음을 추가하지 않았다. 각 모듈은 별도의 Harmony 소유자를 사용하며 계약 불일치/설치 실패 시 해당 기능만 원본 경로로 돌아간다. 기존 액체·씬·오브젝트 수명·지지물·RPC 정책은 그대로다.

## 전용 서버 정리 — 제거된 구현의 기록

이 절의 정책과 실행 경로는 현재 DLL에 포함되지 않는다.

`Game.CollectResourcesCheckPeriodic`의 원본 3599초 due 비교와 조건 분기를 확인하고, 그 안의 유일한 `CollectResources(true)` 호출만 변경한다. 수동 명령·로드·종료·별도의 비주기 정리는 원본 시점대로 실행한다. 전역 `GC.Collect`나 `Resources.UnloadUnusedAssets`를 가로채지 않는다.

- 접속 중인 peer도 포함해 연결이 있으면 pending 요청 하나로 병합한다. 처음부터 비어 있는 서버는 원래 시점에 정리한다.
- 유예 후 서버가 120초 동안 계속 비어 있거나, 최대 지연에 도달하거나, 메모리 여유가 낮거나 확인되지 않으면 정리를 실행한다. pending 확인은 5초 간격이므로 시간 조건은 다음 확인 시점에 반영된다.
- 메모리 판정은 현재 **Windows이며 Windows Job에 속하지 않은 프로세스**에서만 사용한다. `GlobalMemoryStatusEx`의 physical/commit 여유가 각각 `max(1 GiB, 전체의 10%)`보다 크고 memory load가 90% 미만일 때만 유예한다. 이 수치는 보수적인 정책값이며 최적값이나 OOM 방지를 보장하는 값이 아니다.
- 다른 운영체제, Windows Job, 조회 실패는 원래 정리 시점을 유지한다. Linux/cgroup의 한도를 추정하는 구현은 추가하지 않았다.
- 수동 정리를 포함해 원래 `CollectResources`가 정상 반환하면 pending을 지운다. 이는 unload 요청의 제출 확인이지 비동기 완료나 메모리 회수량 확인이 아니다.
- 설정 OFF는 다음 main-thread Update에서 대기 작업을 넘긴다. 원본 호출 실패 또는 다른 prefix의 생략은 성공으로 기록하지 않는다. 한 Update에서 중복 호출하지 않으며 다음 재시도는 5초 간격이다.
- Game 교체·종료에서는 이전 세션 상태를 비우며 원본 종료 정리를 유지한다. 모듈만 해제할 때는 유효한 비종료 세션의 pending을 한 번 제출한 뒤 자기 상태를 정리한다.

Blasted의 씬 인스턴스 정리, 전용 서버에서 비활성인 SkadiNet 클라이언트 GC 유예와는 다른 경로다. 씬 제거의 프레임별 건수 제한은 후속 사용자 요청으로 제거했다. 계속 사람이 있는 서버에서는 자원 정리 비용을 나중으로 옮기고 메모리를 더 오래 보유할 수 있으므로 이 옵션은 기본 OFF로 둔다.

## Heightmap 재빌드 조회

`HaveQueuedRebuild(point, radius)`의 원본 몸체를 fallback으로 유지하면서 빠른 진입 경로를 추가한다. 원본 `GetAllHeightmaps()`의 현재 목록을 순서대로 순회하고, 현재 `IsPointInside(point, radius)`와 인스턴스 `HaveQueuedRebuild()`를 그대로 호출한다. 첫 true에서 반환한다. 영속 타일 캐시·zone 분류·새로운 경계 계산이 없다.

원래 static scratch 목록도 빠른 경로에서 비운다. 앞선 원본 fallback 호출이 남긴 타일을 장기간 붙잡지 않도록 원본의 시작 정리를 유지한 것이다. 이는 이미 재사용하던 목록의 채우기와 두 번째 순회를 줄이는 변경이며, 원본이 매번 목록을 새로 할당했던 것은 아니다.

관련 조회의 원본 IL/분기/예외 영역을 설치 시 검사한다. HarmonyX의 공개 `PatchManager.ToPatchInfo`로 얻은 live 상태 참조를 보관하고, 조회 경계에서는 배열만 읽는다. 반복적인 `Harmony.GetPatchInfo` 래퍼 할당·딕셔너리 잠금·리플렉션/IL 검사는 없다. 관련 함수에 다른 Harmony 패치가 늦게 등록돼도 즉시 원본 경로를 사용하며 해제하면 다시 최적화할 수 있다. live 객체 정체성이 patch/unpatch 동안 유지되는 설치된 HarmonyX 2.9.0 계약을 검사했다. 실행 중 Harmony DLL 교체는 지원 범위가 아니다.

관리형 fixture에서 할당 없는 경로와 조회 비용 감소를 확인했지만 native Transform 비용·실게임 FPS 측정은 아니다. 겹치는 후보나 조기 true가 적은 경우의 이득은 작다.

## 눈 무변경 재빌드

원본 `DoOperation`의 Save와 모든 paint 쓰기·operation metadata를 유지한다. 최종 주 타일 `Poke(1, true)`를 생략하려면 다음 조건을 모두 만족해야 한다.

- 원본 경로에서 확인한 Deep North의 순수 Cultivate paint이며 level/raise/smooth가 없다.
- 시작과 종료 모두 기존 pending rebuild가 없다. 이미 예약된 Full/PaintOnly 갱신을 취소하지 않는다.
- 실제 원본 `getMask`가 반환한 입력과 기록될 결과, 기존 paint 배열 값이 **유한한 float의 비트 단위까지** 같다. 8-bit 양자화 또는 해시 일치로 판정하지 않는다.
- `m_modifiedPaint`는 이미 true였으며 모든 관찰한 입력/쓰기 쌍이 일치한다. 작은 변화, signed-zero 변화, 첫 수정 표시, 불확실한 입력은 원본 Poke를 유지한다.
- 경계 셀이 없고 배열·타일·폭/stride 정체성이 그대로다. 경계는 이웃 전파와 결합되므로 보수적으로 제외한다.
- 재진입이 없고 관련 원본 동작 계약 및 활성 Harmony 패치 계약이 유지된다.

기존 입력을 관찰하므로 texture/GetMask를 다시 조회하지 않는다. 작업별 상태를 thread-local pool에서 재사용하고 finalizer로 예외/중첩 상태를 복구한다. 다른 Harmony 코드가 DoOperation, InternalDoOperation, PaintCleared, getMask, Save, Poke 또는 그 요청 helper를 변경하면 무변경 증명을 사용하지 않는다. 필요한 원본 메서드의 정규화 IL 검사는 assembly hash/MVID/version/token/분기 offset을 허용 조건으로 쓰지 않는다. 구조가 바뀌면 기능을 생략하며, 의미상 동일한 모든 재작성까지 자동 수용한다는 의미는 아니다.

이웃 타일 Poke와 ResetGrass는 원본대로다. 저장 대기열, 소유권 이전 flush, 마지막 값을 다시 붙여 저장하는 처리는 없다. 실제 작은 변화는 원본 시점에 저장/전송한다. 원본 paint 연산·Save의 hash scan과 실제 변경의 직렬화/압축 비용은 남는다. 작업은 타일 소유자가 하므로 서버에만 설치해 모든 클라이언트 소유 타일에 적용되는 기능은 아니다.

## 당시 빌드·검증 기록

`dotnet build BlastedSwimmingTarredBugFix.sln -c Debug -p:DeployToGame=true`는 경고·오류 0개로 완료했다. 최종 ServerSync 병합 후 Steam `BepInEx/plugins/BlastedSwimmingTarredBugFix.dll`에 자동 복사했고 출력/설치 DLL SHA-256이 일치한다.

`2D9BA5F8EC74778450C6BE116B56658B6004BC206CFBC8497B9377A90D95D9FF`

설치된 컴파일 참조는 보관된 원본 1.0.21 클라이언트 DLL과 SHA-256 `9F959C0396EC4240D47FCBE5D0D062C428CC627244506DB5EA567F9D77B2B769`이 일치한다. 게임 DLL을 publicize하지 않았다.

| 검사 | 결과 |
| --- | --- |
| 정리 정책/수명 fixture | 58개, 정상 x64 Mono 종료. due·빈 서버·기한·메모리·OFF·실패/다른 prefix·재시도·종료 검사. |
| 정리 최종 DLL/원본 계약 | 클라이언트·서버 각각 23개, 정상 종료. 원본 due IL·변경 거부·한 호출만 치환·실제 병합 helper 검사. |
| Heightmap fixture | 89개, 정상 x64 Mono 종료. 현재 목록/경계/순서/상태·원본 복귀·늦은 패치·할당 및 scratch 보유 해제 검사. |
| Heightmap 최종 DLL/원본 계약 | 클라이언트·서버 각각 31개, 정상 x64 Mono 종료. 원본 IL·변경 거부·private scratch 접근·실제 원본 detour 진입/복귀 검사. |
| 눈 원본/최종 DLL | 클라이언트·서버 각각 101개(링크 소스 91 + 병합 DLL 10), 정상 x64 Mono 종료. 실제 hook 설치, 정확한 쓰기/증명, 예외/중첩, 원본 IL·변경 거부와 늦은 외부 패치 검사. |
| 기존 런타임 최적화 회귀 | 최종 DLL과 양쪽 원본 각각 513개, 정상 x64 Mono 종료. |
| 기존 씬 수명·지지물 fixture | 36개·40개 통과. |

[Heightmap 검사](../tests/HeightmapRebuild/README.md), [눈 검사](../tests/SnowRebuild/README.md), [기존 런타임 검사](../tests/RuntimeOptimizations/README.md)에 재현 절차와 세부 범위를 보관한다. [제거된 정리 검사](../tests/ResourceCleanup/README.md)는 과거 결과만 보존하며 현재 실행할 테스트 프로젝트는 아니다.

전체 BepInEx/ServerSync 플러그인 시작, 실제 Unity 월드·native texture·asset unload·멀티플레이·실서버 프레임 시간은 실행하지 않았다. 일부 원본 hook 설치에서 독립 호스트의 Unity.Time 내부 호출 JIT 경고가 나오지만 관련 검사는 정상 runtime cleanup·exit 0을 확인했다. 이 결과를 실제 게임 성능 개선이나 모든 외부 모드와의 호환성 보장으로 확대하지 않는다. Release·ZIP·버전 변경·게시도 하지 않았다.
