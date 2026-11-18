# 전용 서버 정리·Heightmap·눈 처리 후보 검토

2026-11-07 검토 기록. 당시 Blasted 1.2.6 개발 소스, SkadiNet 개발 소스, 제공된 CommunityPatch 0.42.0 디컴파일과 보관된 원본 Valheim 1.0.21을 대조했다. 아래 표의 미구현 상태와 제안은 검토 당시 기준이다. 같은 날 후속 승인으로 전용 서버 정리 유예, Heightmap 재빌드 대기 단일 순회, 눈의 제한된 무변경 Poke 억제를 구현했다. **최신 적용 범위·설정·검증은 [선별 구현 기록](terrain-server-optimizations.md)을 따른다.** 실게임 성능을 측정한 결과는 아니다.

**후속 변경:** 전용 서버 정리 유예와 관련 두 옵션은 사용자 요청으로 제거했다. 현재는 바닐라 정리 시점을 따른다. 아래 서버 정리 제안은 채택 후 폐기한 설계의 역사이며, 현재 구현·권장 설정으로 해석하지 않는다. Heightmap·눈 최적화는 유지한다.

## 권장 범위

| 후보 | 현재 상태 | 권장 |
| --- | --- | --- |
| 전용 서버 주기 asset 정리 유예 | 당시 미구현 → 구현 후 사용자 요청으로 제거 | 아래의 유예 정책은 과거 검토 기록이다. 현재 Blasted에는 옵션이나 유예 기능이 없다. |
| Heightmap 조회 인덱스 | 미구현 | `FindHeightmap(Vector3)`에 한정한 별도 실험. 그 전에 캐시 없이 `HaveQueuedRebuild`의 중간 목록/두 번째 순회를 줄이는 작은 변경을 우선 검토한다. |
| 눈의 실제 무변경 재빌드 억제 | 미구현 | 우선 구현 후보. 원본 저장 시점과 데이터는 유지하고, 실제 입력/출력과 상태가 동일함을 확인할 수 있는 요청만 생략한다. |
| 눈 저장을 수 초간 미루는 묶음 | 미구현 | 이번 첫 묶음에서는 보류. 필요하면 별도 기본 OFF 실험으로 개발한다. 저장·전송 지연과 소유권/언로드 보존까지 포함한 기능이다. |

앞서 제시했던 지지물 조회 개선, 조리대 슬롯 키, 반복음 중복 등록 방지는 이미 현재 Blasted에 선별 구현되어 있다. [기존 구현 범위](runtime-adoption.md)를 따른다. 여기의 세 후보는 기존 씬 제거 예산으로 대체되는 기능이 아니며 CommunityPatch 설치를 요구하지 않는다.

## 1. 전용 서버 정리 시점 — 폐기된 후보의 검토 기록

원본 `Game.Awake`는 3600초 간격으로 `CollectResourcesCheckPeriodic`을 예약한다. 해당 메서드가 마지막 정리 시각을 확인한 뒤 `CollectResources(true)`를 호출하면 `Resources.UnloadUnusedAssets()`를 요청하고 시각을 갱신한다. 이 메서드에 명시적인 `GC.Collect()`는 없다. 수동 명령·월드 로드·종료에도 별도의 직접 호출이 있다.

가장 작은 구현은 **주기 확인 메서드 안의 유일한 `CollectResources(true)` 호출만 치환**하는 방식이다. 원본 due 조건을 유지하면서 `m_lastCollectResources`의 비공개 접근을 추가하지 않아도 된다. 전역 `Resources.UnloadUnusedAssets` 또는 `GC.Collect`를 가로채지 않는다. `Game.IsShuttingDown()`, `ZNet.IsDedicated()`, `GetPeers().Count` 같은 원본 공개 API를 우선한다. ready peer 수만 세면 접속 중인 사람을 놓치므로 전체 peer 수를 사용한다.

권장 정책:

- 처음부터 서버가 비어 있으면 원래 정리 시점을 유지한다. 접속자가 있으면 대기 요청 하나로 합친다.
- 유예한 요청은 서버가 일정 시간 계속 비었을 때 처리한다. 예를 들어 120초는 참고 구현과 같은 시작 후보이며 최적값으로 검증된 값은 아니다.
- 최대 유예는 유한하게 둔다. 초기 후보는 원래 예정 시점부터 추가 1시간 정도이며, CommunityPatch의 기본 12시간이나 `0=무제한`을 그대로 적용하지 않는다.
- 메모리 압박 시에는 유예를 끝낸다. pending 중에만 저빈도로 확인한다. managed heap 하나를 전체 메모리로 취급하지 않고, 플랫폼/컨테이너 한도를 알 수 없을 때 충분한 여유가 있다고 가정하지 않는다. 신뢰할 수 있는 판정을 만들 수 없는 환경에서는 원래 주기를 유지하는 쪽이 낫다.
- 수동·로드 등 다른 경로로 정리가 실제 실행되면 기존 pending을 소거한다. 설정 OFF는 다음 안전한 main-thread 경계에서 대기 정리를 넘기고 원래 정책으로 복귀한다. 종료/인스턴스 교체 시 자기 상태만 정리하며 원본 종료 정리를 추가로 지연하거나 중복 실행하지 않는다.

CommunityPatch는 메모리를 전후 로그로 관찰하지만 메모리 압박을 유예 해제 조건으로 쓰지는 않는다. 다른 경로에서 정리됐는지도 pending과 맞추지 않아 수동 정리 뒤에 밀린 요청이 다시 실행될 수 있다. 이 부분은 참고 구현과 다르게 설계하는 편이 좋다.

검토 당시 Blasted의 `SceneRemovalBudget`은 씬 객체 제거 횟수를 분산했다. 이 예산은 후속 사용자 요청으로 제거했으며 현재 `SceneObjectCleanup`은 건수 제한 없이 객체 검증·정리를 수행한다. SkadiNet의 `ClientStutterGuard`는 `GC.Collect`를 다루며 전용 서버에서는 비활성이다. 위의 좁은 범위라면 서로 이중으로 유예하지 않는다. 기대 효과는 시간당 asset 정리의 끊김을 덜 불편한 시간으로 옮기는 것이며, 전체 정리 비용이나 메모리 사용량이 항상 줄어드는 것은 아니다.

검증: 주기/수동/로드/종료 호출 구분, 전용 서버와 호스트 구분, 접속 중 handshake, 빈 서버 안정 시간, 영구 접속·최대 지연, 메모리 압박/측정 불가, 설정 해제, 다른 정리 후 중복 방지, Game 교체, 다른 prefix가 원본을 생략한 경우. 실제 서버에서는 정리 전후 프레임 시간과 메모리를 함께 비교한다.

## 2. Heightmap 조회

원본 point 조회는 `s_heightmaps`를 순서대로 탐색해 **첫 일치 객체**를 반환한다. 경계를 포함하므로 폭 64 타일 두 개의 중심이 x=0과 x=64이고 조회가 x=32이면 둘 다 일치한다. 단순 `zone → 최신 Heightmap 하나`는 원본 반환 객체를 바꿀 수 있다. 범위 overload는 모든 일치를 원래 순서대로 결과 목록에 덧붙인다.

CommunityPatch 0.42.0의 인덱스를 그대로 이식하면 안 되는 추가 근거가 있다. 원본의 `IsDistantLod` setter도 `s_heightmaps`에 등록/해제한다. `TerrainLod.CreateMesh`는 `AddComponent<Heightmap>() → width/scale 설정 → IsDistantLod=true` 순서인데, 참고 인덱스는 Awake/OnDestroy/Regenerate만 추적한다. 원본 목록에서 빠진 distant tile을 별도 인덱스에 남길 수 있다.

또한 `GetAllHeightmaps()`는 mutable 원본 List를 반환한다. List 변경 횟수로 등록/순서 변경은 추적해도 타일의 위치·크기 직접 변경까지 알 수는 없다. 현재 후보의 경계를 재검사하는 것만으로 다른 셀에서 이동해 들어온 앞선 타일을 발견할 수 없다. 이런 변경의 추적 계약이 불완전하면 인덱스를 활성화하지 않거나 원본 검색으로 복귀해야 한다.

권장 순서:

1. `HaveQueuedRebuild(point, radius)`가 중간 목록에 겹치는 타일을 모은 뒤 다시 도는 것을 단일 순회·조기 반환으로 줄이는 작은 개선을 먼저 검토한다. 현재 타일 범위와 원본 bool 결과를 유지하며 캐시 무효화가 필요 없다. 기존 목록은 static 재사용이므로 새 할당 제거라고 설명하지 않는다.
2. 본격 인덱스는 단일 지점 `FindHeightmap(Vector3)`만 별도 로컬 기본 OFF 실험으로 시작한다. 셀별 복수 후보·원본 등록 순서·공유 경계·큰 타일을 처리한다. 활성화 시 기존 목록 구성, distant 전환, 이동/크기/등록 변경, 파괴·월드 종료까지 포함한다.
3. 활성 타일 수, 호출 수, 후보 수, 인덱스 갱신 비용과 원본 대비 반환 **객체 참조**를 비교한다. 원본 이중 조회는 임시 검증에만 사용한다.

이득 범위는 Heightmap point lookup과 이를 사용하는 일부 biome/식물/지형 작업이다. `ZoneSystem.GetGroundHeight`와 `ClutterSystem.GetGroundInfo`의 Physics.Raycast는 별개이며 이 인덱스로 줄지 않는다. EnvMan은 이미 이전 타일을 캐시하고, 여러 건축/스폰 조회는 초기화 때만 실행한다. 따라서 모든 지형 조회를 크게 줄이는 패치라고 단정할 수 없다. raycast 대체·biome 결과 캐시·범위 조회 재작성은 이번 좁은 후보에 함께 넣지 않는다.

검증: 동일 셀 중복, 경계/모서리/음수 좌표, 등록 순서 반전, 큰/작은 타일, distant 전환, Awake 이후 크기 설정, 파괴/재생성, 목록 재정렬, 이동, 월드 교체, 옵션 OFF·미지원 계약 fallback. 활성 타일이 적은 상황에서는 관리 비용이 더 클 수 있다.

## 3. 눈 저장과 재빌드는 분리

원본에도 다음 최적화가 있다.

- `TerrainComp.Save(paintOnly)`는 paint hash가 같으면 직렬화/압축/ZDO 쓰기를 생략한다. hash 계산 자체는 남고 해시 일치가 충돌 없는 동일성 증명은 아니다.
- `Heightmap.Poke(1, paintOnly)`는 지연 요청을 보관하므로 같은 프레임의 요청이 합쳐진다. paint-only 경로는 mesh/collider 재생성 일부를 이미 생략한다.

남는 후보는 프레임을 가로질러 반복되는 실제 무변경 paint 재생성과 grass 갱신이다. 원본 저장 시점을 그대로 두고 이것부터 좁게 줄이는 편이 합리적이다. 이 단계는 원본 hash scan이나 실제 변화가 있는 직렬화/압축 비용까지 없애지는 않는다.

실제 paint 작업은 해당 타일 소유자가 처리한다. 전용 서버에만 적용해 모든 클라이언트 소유 타일을 최적화하는 기능은 아니다. 현재 목표인 서버와 클라이언트의 Blasted 설치 범위에서 각 소유자 경로를 다뤄야 한다. 실제 변경이 원격으로 전달될 때 관찰자의 `CheckLoad`가 하는 full rebuild는 이 좁은 패치의 대상이 아니다.

단순 전후 배열/해시 비교만으로는 부족하다. `PaintCleared`의 입력 mask는 pending 상태에 따라 TerrainComp 배열 또는 Heightmap texture에서 읽힌다. `m_modifiedPaint` 상태도 바뀔 수 있다. 타일 경계에서는 이웃 TerrainComp에 쓰고 그 이웃에 별도 Poke를 요청한다. 따라서 실제 읽은 값·쓴 값·상태를 작업별로 추적하고, 기존의 full rebuild나 다른 pending 요청은 취소하지 않아야 한다. 전역 static 플래그 하나로 중첩 작업을 판단하지 않는다.

첫 구현은 검증 가능한 **해당 타일의 무변경 Poke 생략**부터 한정할 수 있다. 이웃 변경을 완전히 추적하지 못하면 이웃 Poke와 영역 ResetGrass는 원본을 유지한다. 원본 Save·revision·전송 시점은 그대로 둔다. 작은 실제 float 변경이나 첫 modified 상태를 8-bit 양자화 때문에 버리지 않는다.

CommunityPatch 0.42.0은 색을 8-bit로 양자화한 visible hash를 사용하고 기본 5초까지 Save를 미룬다. 이는 단순 무변경 제거와 달리 authoritative TCData의 저장/전송 시점을 바꾸며 원격 반영 지연을 만든다. 화로마다 초당 몇 번 실행되는지는 prefab interval까지 확인해야 하므로 참고 모드의 설명만으로 특정 빈도나 FPS 이득을 확정하지 않는다.

저장 지연을 도입하려면 별도 단계가 필요하다.

- 월드 저장 snapshot 생성 전에 마지막 dirty 값을 반영한다. 클라이언트가 소유한 변경은 서버 PrepareSave 한 곳을 가로채는 것만으로 보존되지 않는다.
- 소유권을 넘기거나 원격 revision을 Load해 배열을 덮기 **전**에 처리해야 한다. 소유권 상실 후 무조건 Save하는 방법은 권한·최신 상태를 침해할 수 있다.
- 원본 씬 제거/종료는 OnDestroy 전에 view와 ZDO를 분리할 수 있다. 현재 Blasted도 `TryCleanup`에서 Destroy를 예약한 뒤 `_viewZdo = null`로 분리한다. Game 종료는 scene shutdown 뒤 네트워크 save가 이어진다. `TerrainComp.OnDestroy`만으로는 충분하지 않으며 Blasted 자신의 분리 직전 경계도 고려해야 한다.
- UID/객체 재사용, 새 owner의 변경, pending 중 옵션 OFF, 다른 terrain 작업, 저장 실패와 재시도, 예외/종료를 보존해야 한다. 무조건 private ZDO 참조를 재부착해 저장하는 방법을 기본 해법으로 삼지 않는다.

이 비용을 감수할 만큼 실제 변화 저장이 병목인지 확인한 뒤 별도 기본 OFF 옵션으로 검토하는 편이 좋다. 첫 묶음에는 포함하지 않는다.

## 근거와 범위

원본 클라이언트 루트: `C:/Users/blizz/.codex/references/valheim/snapshots/client-b26249040-windows-x64-20261029T094619Z-depot-restored/derived/ilspy-9.1.0.7988-r1/assemblies/assembly_valheim/csharp`.

원본 서버 루트: `C:/Users/blizz/.codex/references/valheim/snapshots/dedicated-server-b26266951-windows-x64-20261029T094713Z-depot-restored/derived/ilspy-9.1.0.7988-r1/assemblies/assembly_valheim/csharp`.

| 근거 | 주요 위치 |
| --- | --- |
| 원본 Game/ZNet | Game:261·310·321·333·382·410, 서버 ZNet:2213·2315·2811. 주기·공개 API·종료 순서. |
| 원본 Heightmap/TerrainLod | Heightmap:155·183·219·269·312·1108·1123·1157, TerrainLod:73·151. 등록/경계/순서/지연 처리. |
| 원본 TerrainComp | :153·197·415·738·771. 저장 생략/로드/작업/이웃 전파/입력 mask. |
| 원본 호출 범위 | ZoneSystem:2738, ClutterSystem:155·206·335, EnvMan:696. raycast와 기존 캐시 구분. |
| 참고 모드 | [HourlyAssetUnloadPatch](../../OverallPerformance/refer/decompiled/ValheimCommunityPatch-0.42.0/ValheimCommunityPatch.Patches.Performance/HourlyAssetUnloadPatch.cs), [HeightmapLookupPatch](../../OverallPerformance/refer/decompiled/ValheimCommunityPatch-0.42.0/ValheimCommunityPatch.Patches.Performance/HeightmapLookupPatch.cs), [SnowPaintSavePatch](../../OverallPerformance/refer/decompiled/ValheimCommunityPatch-0.42.0/ValheimCommunityPatch.Patches.Performance/SnowPaintSavePatch.cs). |
| 현재 구현 | [Blasted SceneObjectLifecycle](../SceneObjectLifecycle.cs), [SceneObjectCleanup](../SceneObjectCleanup.cs), [SkadiNet ClientStutterGuard](../../SkadiNet/Gameplay/ClientStutterGuard.cs). |

해당 Heightmap/TerrainLod/TerrainComp/TerrainOp/Fireplace의 클라이언트·서버 추출 소스가 동일한 것을 확인했다. 게임 전체나 모든 모드 조합의 호환성 보장을 뜻하지 않는다. 기존 자료를 재사용했고 publicize·새 전체 디컴파일·실게임 테스트는 수행하지 않았다. 구현 승인이 있으면 선택한 기능의 원본 계약/격리 검사를 추가한 뒤 Debug 빌드·로컬 DLL 갱신을 수행하는 범위가 적절하다.
