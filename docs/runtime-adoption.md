# 자체 런타임 기능 도입과 검증

2026-11-09 갱신. 목표 구성은 **Blasted + SkadiNet**이며 CommunityPatch/NPS/ontrigger Optimizations는 설치 의존성이 아니다. 모드 버전 1.2.6은 유지하고 개발용 Debug DLL만 갱신한다.

**최신 상태 — 액체 활성화 설정 하나로 정리:** `TerrainReadyQueueCapacity` 옵션과 완료 지형 큐 확장 기능을 제거했다. 원본 작업 스레드와 완료 큐 16개를 사용한다. `LockConfiguration`은 cfg 없이 ServerSync의 공개 `IsLocked=true` 정책으로 고정하며 기존 관리자 예외와 로컬 설정 편집은 유지한다. `BoundsPadding`은 내부 0.75m 상수로 고정하고 별도의 실제 겹침 여유 0.35m는 바꾸지 않았다. 사용자 설정은 서버 동기화되는 `[Liquid] Enabled=true` 하나다. 기존 cfg의 Enabled 값은 보존하고 제거된 키는 읽지 않는다. 지형 컴파일러 중복 정리·눈·Heightmap·TTL 등 다른 자동 수정은 유지한다. [현재 설정과 변경 범위](configuration-simplification.md). 아래 검증 수치와 해시는 각 이전 단계의 기록이다.

이번 설정 정리 후 Debug 빌드·ServerSync 병합·게임 폴더 복사는 경고/오류 0개로 완료했다. 최종 병합 DLL의 설정 검사 원본 클라이언트/서버 각 30개와 기존 런타임 검사 514개가 정상 Mono 종료로 통과했다. 출력/설치 SHA-256은 `F2190E8060800A5DC1CCCCA086431F2F2870E98F8FC2D9C64DF2B6812DFC0913`로 일치한다. 실제 게임 실행·버전 변경·Release/ZIP·게시는 하지 않았다. [검증 범위](configuration-simplification.md#검증과-로컬-배포).

**이전 단계 — 구역별 지형 컴파일러 중복 정리:** 전역 중복 집합 전체에서 하나만 남기던 원본 정책을 구역별 최대 작업 횟수 선택으로 바꿨다. 정렬 없는 선택, 정상 로드·등록·revision 검증, 원격 소유권 유지와 지연 재빌드를 사용하며 새 옵션은 없다. 최종 병합 DLL의 원본 클라이언트/서버 격리 검사 각 140개, 기존 런타임 514개·씬 수명 34개가 정상 Mono 종료로 통과했다. Debug 빌드·병합·게임 폴더 복사는 경고/오류 0개이며 출력/설치 SHA-256은 `6C22C5DCC48FFCFF69E08AA321B86A3B9560A3FAE5E55506654014EF6B05A322`로 일치한다. 실제 게임·멀티플레이 실행은 확인하지 않았다. [정책과 검증 범위](terrain-compiler-cleanup.md).

**이전 단계 — 유휴 비반복음 수면 기능 제거:** `IdleOneShotSounds` 옵션과 `RuntimeOptimizations.IdleSounds`의 목록 제외·복귀·주기 감시 전체를 제거했다. 기존 cfg에 항목이 남아 있어도 바인딩하거나 읽지 않는다. `ZSFX`는 바닐라 갱신 경로를 사용하며 `LoopingSoundRegistration`과 제작 탭 중복 사운드 수정은 유지한다. 완료된 재질 페이드의 씬 종료 정리는 독립 훅으로 보존한다. `Runtime optimizations`의 설정은 로컬·재시작 항목인 `TerrainReadyQueueCapacity=32` 하나이며 전체 설정은 3개 섹션·4개 항목이다.

원본 유휴 음원은 이미 짧은 검사 후 반환한다. 기존 구현은 재생 중인 음원에도 추가 상태 조회를 하고 수면 목록·1초 주기 감시를 관리했지만, 실게임에서 이를 상쇄하는 장시간 유휴 객체 수와 성능 이득은 측정하지 않았다. 직접 `AudioSource.Play()`로 시작해 감시 사이에 끝난 짧은 재생은 관찰하지 못할 수 있으므로 모든 재생의 wrapper 복귀를 최대 1초로 보장할 수도 없다.

이번 제거 후 Debug 빌드·ServerSync 병합·로컬 게임 DLL 갱신은 경고/오류 0개로 완료했다. 원본 1.0.21 클라이언트 DLL을 사용하는 런타임 격리 검사 **514개**가 x64 Mono 정상 cleanup·exit 0으로 통과했다. 완료 페이드의 캐시 적용 후 씬 종료 훅이 캐시를 비우는 경로도 검사했다. 최종 DLL의 유휴 음원 타입·설정 문자열·ZSFX 갱신 목록 접근이 제거되고 반복음 등록·제작 탭·방충·Terrain 모듈과 ServerSync 병합이 유지됨을 확인했다. 출력/설치 SHA-256은 `9697D9E4AEC4074AE8F12B6031700ADB7B6EBA1AFF1E82525D1B86ACA6C49AC9`로 일치한다. 결과는 `tests/RuntimeOptimizations/idle-sound-removal-results.txt`에 기록했다. 실제 게임 실행·Release/ZIP·버전 변경·게시는 하지 않았다. 아래 해시와 검사 수치는 각 이전 단계의 기록이다.

**이전 단계 — 런타임 설정 정리:** 당시 `Runtime optimizations`에는 `IdleOneShotSounds=true`와 `TerrainReadyQueueCapacity=32`를 남겼다. 나머지 10개 기능은 개별 옵션 없이 자동 적용하며 기존 계약 검사·실패 격리·지원하는 원본 복귀 경로를 유지했다. 삭제한 옵션은 cfg에 남은 `false`도 읽지 않으며 숨겨진 고급 설정으로 유지하지 않는다. 지지물·Heightmap·TTL·눈 모듈의 설치 함수에서는 설정 인자도 제거했다. 당시 유지했던 유휴 비반복음 수면과 1초 주기 감시는 위 후속 변경으로 제거됐다. Liquid/ServerSync 설정은 그대로다.

Debug 빌드·병합·로컬 게임 DLL 갱신은 경고/오류 0개로 완료했다. 기존 런타임 513개, 지지물 fixture 40개, Heightmap fixture 89개와 원본 클라이언트/서버 각 31개, TTL 원본 클라이언트/서버 각 185개, 눈 원본 클라이언트/서버 각 101개가 통과했다. Mono 검사는 정상 cleanup·exit 0을 확인했다. 삭제된 설정 관련 검사만 자동 설치/재설치 또는 설치 중복 방지 검사로 조정했고 기존 동작·중단·원본 복귀 검사는 유지했다. 최종 DLL에서 제거한 10개 설정 문자열이 없고 남긴 설정과 설정 인자 없는 설치 함수가 있음을 확인했다. 최종 출력/설치 SHA-256은 `89AA81D1A784B4356D65B4C9F5D6D5797FB5C32955A9DB9081E5B8AFFF37BE03`로 일치한다. 실제 게임 실행·버전 변경·Release/ZIP/게시는 하지 않았다. 이번 결과는 각 fixture의 `config-cleanup-*.txt`와 런타임의 `config-simplification-results.txt`에 기록했다.

**직전 기능 추가 — 2026-11-07:** 제작/업그레이드 탭 중복 사운드 수정과 방충 효과의 원격 AI 판정 보완을 기본 활성·별도 설정 없이 추가했다. 기존 CraftingTabSoundFix의 동일 클릭/동일 프리팹 재사용을 클라이언트 모듈로 통합했다. 방충 효과는 로컬 플레이어의 실제 활성 목록을 자기 ZDO에 변경 시에만 게시하고, 원격 AI의 원본 false 판정만 보완한다. 시작/종료 증감 카운터와 CommunityPatch 의존성은 없다. [제작 탭](crafting-tab-sound.md) · [방충 상태](bug-repellent-sync.md)

최종 Debug 빌드·ServerSync 병합·로컬 게임 복사는 경고/오류 0개로 완료했다. 원본 1.0.21 기반 제작 탭 검사 60개, 최종 병합 DLL의 방충 검사 클라이언트/전용 서버 각 76개, 기존 런타임 검사 513개가 x64 Mono 정상 종료(exit 0)로 통과했다. 방충 갱신의 준비된 0/1/3 대상 fixture에서 추가 할당 0 bytes/update와 무변경 시 ZDO revision 유지도 확인했다. 이는 Unity native 동작을 일부 대체한 격리 검사이며 실제 오디오·입력·멀티플레이 검증은 아니다. 최종 DLL의 설치/종료 연결, ServerSync 병합, 외부 모드 의존성 부재를 메타데이터로 확인했다. 출력/설치 DLL SHA-256은 `0831950DE7FDD022A25D565569DB1F2863DBB1C413E66ECFE0D79764FEF303CB`로 일치한다.

Steam plugins의 독립 `CraftingTabSoundFix.dll`은 BepInPlugin GUID와 SHA-256을 확인한 뒤 `C:/Users/blizz/Documents/Codex/2026-11-07/blasted-runtime-fixes/disabled-plugins/CraftingTabSoundFix-20261107-173615.dll`로 이동해 보관했다. 원본/백업 SHA-256은 `4C5829E050C0FCA7594C17DA47AD3FEA42F4B4843EA17C945A15BC7195FF484C`다. 독립 DLL을 유지하는 다른 설치 환경에서는 Blasted의 해당 모듈이 자동으로 양보한다. 기피주 사용자와 AI 실행 측 모두 이번 수정이 필요하므로 서버와 모든 클라이언트에 같은 개발 DLL을 적용해야 한다. 버전 1.2.6 유지, Release/ZIP/게시는 수행하지 않았다.

**앞선 설정 정리 — 2026-11-07:** 사용자 요청으로 전용 서버 정리 유예 기능과 `DedicatedResourceCleanup`·`ResourceCleanupMaxDelayMinutes` 설정도 제거했다. 바닐라 자원 정리 시점을 그대로 따르며, 앞서 제거한 `SceneRemovalsPerFrame`도 복원하지 않는다. 다른 런타임 최적화와 씬 수명 보호는 유지한다. 아래 구현 순서와 해시는 각 변경 당시 기록이다.

이 최종 제거 후 Debug 빌드·ServerSync 병합·로컬 게임 배포는 경고/오류 0개로 완료했다. 원본 클라이언트 기반 기존 런타임 검사 513개가 x64 Mono 정상 종료로 통과했다. 최종 DLL에서 두 옵션 문자열, 정리 정책·메모리 검사 타입, `Game.CollectResources`·`CollectResourcesCheckPeriodic` 참조가 없고 Terrain·TTL 모듈은 유지됨을 확인했다. 출력/설치 DLL SHA-256은 `48AD22E71298028FA32F94066958370B0D464AF401A19FA1D1E9C7E62E85E6AA`로 일치한다. 실제 게임 실행·Release·ZIP·버전 변경·게시는 하지 않았다.

**2026-11-07 초기 후속 구현 기록:** 당시 전용 서버의 시간당 자원 정리 유예(기본 OFF), Heightmap 재빌드 대기 조회 단일 순회(기본 ON), 정확히 무변경인 북부 내부 셀의 주 타일 재빌드 억제(기본 ON)를 추가했다. 저장/전송 시점은 유지하며 Heightmap 영속 인덱스와 눈 저장 지연은 넣지 않았다. 그 단계의 DLL 해시·설정·검증은 [후속 구현 기록](terrain-server-optimizations.md)에 보관한다. 아래 해시는 이전 구현 단계의 기록이다.

**2026-11-07 추가 사용자 요청:** `SceneRemovalsPerFrame` 옵션과 프레임별 제거 예산을 제거했다. 씬 객체 검증·조기 정리·로딩 회복은 유지하며 각 호출의 제거 후보 전체를 처리한다. 이전 cfg의 미등록 항목은 읽지 않는다.

이 제거 이후 Debug 빌드·최종 ServerSync 병합·로컬 게임 복사는 경고/오류 0개로 완료했다. 수정된 씬 수명 fixture 34개(단일 호출 600개 처리와 동일 프레임 재호출 포함), 원본 클라이언트 기반 기존 런타임 검사 513개가 x64 Mono 정상 종료로 통과했다. 최종 DLL에서 예산 타입과 설정 바인딩이 없고 보호용 씬 정리 타입은 남는 것을 확인했다. 출력/설치 DLL SHA-256은 `2D634DCD2CEDB220FE9DF417EC9DFE3ABCEAE4B28A7B63A2BD80901F7DFB5665`로 일치한다. 실제 게임 실행·Release·ZIP·게시·버전 변경은 하지 않았다.

## 이번에 구현한 기능

| 기능 | 구현과 정책 |
| --- | --- |
| 죽은 view 조기 정리 | `ZNetView.OnDestroy`의 원래 asset 해제 이후 scene·manager·ZDO UID·현재 view 등록을 재검증한다. ghost는 제외한다. |
| 로딩 회복 | 실패한 `IsAreaReady`의 실제 임시 목록에서 죽은 mapping만 최대 초당 한 번 정리한다. SkadiNet의 층 필터를 유지하며 준비 완료를 강제로 반환하지 않는다. |
| 씬 제거 보호 | 현재는 건수 제한 없이 후보 전체를 처리한다. 제거 직전 key/view/UID 검증과 실패 항목의 재시도를 유지한다. 초기에 추가했던 프레임별 250회 예산과 설정은 사용자 요청으로 제거했다. |
| 충돌 배열 제거 | Character, ImpactEffect, FloatingTerrain의 지원하는 IL 표현만 `contactCount`/`GetContact`로 치환한다. 전역 contacts 배열을 공유하지 않는다. |
| 거리·핫바 할당 제거 | 거리의 세 값 배열과 핫바 key 문자열 포맷/boxing을 제거한다. NaN·signed zero를 포함한 비교 순서와 culture별 key 포맷을 보존한다. |
| 완료 페이드 | 실제 완료 필드와 마지막 적용 기록이 일치할 때 반복 material block 쓰기를 생략한다. 재시작·renderer 목록 변경·block 교체 시 원래 업데이트로 돌아간다. |
| 조리대 슬롯 키 | `GetSlot`/`SetSlot`의 item/time/status 키 세 곳씩을 정수 해시 경로로 치환한다. 0~63번만 정적 캐시하며 나머지는 원래 culture 문자열 해시로 계산한다. cheated·sender/playerID·기본값 처리를 유지한다. `IsEmpty`/`GetFreeSlot`까지 변경한 것은 아니다. |
| 반복음 중복 등록 | 같은 ZSFX 참조가 이미 AudioMan 목록에 있으면 재등록·파괴 이벤트 중복 구독을 생략한다. 서로 다른 Unity 객체를 fake-null 같음으로 합치지 않으며 원래 재생·제거 정책을 유지한다. |
| 지지물 조회 | `UpdateSupport`의 자기 collider 포함 검사 두 곳을 직접 배열 조회로 치환하고 `GetCOM`의 한 호출 안에서 Transform을 재사용한다. 원래 지원 캐시·계층 조회·계산 주기·내구도 규칙은 유지한다. |

물 material 캐시는 매번 교체를 감지하면 native 조회가 남고, 감지를 늦추면 반영 지연이 생겨 제외했다. 지지물의 collider→WearNTear 추가 캐시도 제외했다. 원본에 이미 지지력 캐시가 있고, 콜백 중 부모/컴포넌트 변경을 정확히 감지하면 추가 캐시의 이익이 불명확하다. 적응형 송신창·건축물 휴면·눈 저장 묶음·지형/렌더러 재작성은 이번 구현에 포함하지 않는다. 생물 동기화 억제는 SkadiNet에 별도로 도입한다. CommunityPatch 전 기능 대체를 뜻하지 않는다.

## 객체 수명 방어

- ZDO는 UID가 바뀌며 재사용되는 객체다. 제거 후보는 한 호출 안에서만 보관하며 적용 직전 UID, manager의 UID→객체 등록, scene의 key→view 등록을 확인한다.
- owned nonpersistent ZDO는 `DestroyZDO`가 즉시 제거하지 않고 전송 대기열에 넣는다. 이 경우 `ResetZDO`를 호출하지 않고 view의 private 필드만 캐시된 Harmony 접근자로 분리하며 `Created=true`를 유지한다.
- dictionary에 없는 `Created=true` ZDO는 정상적인 삭제 대기일 수 있으므로 로딩 복구가 임의로 초기화하지 않는다.
- 잘못된 view가 다른 ZDO를 가리키면 그 view는 파괴하지 않는다. mutable key로 dictionary lookup이 실패하면 새 ZDO를 변경하지 않고 경고한다. 손상된 dictionary를 전면 재작성하는 복구는 제공하지 않는다.
- 전송 대기열 추가·Unity Destroy 예약이 실패하면 등록과 연결이 남는다. 하나의 실패 때문에 이미 처리한 항목을 vanilla로 다시 처리하지 않는다. 대기열 추가 후 Destroy 예약이 실패한 극단적 경우에는 재시도 시 같은 UID의 멱등적인 파괴 요청이 중복될 수 있다.
- 씬 종료 때 scene 참조·복구 타이머를 해제한다. native 객체를 파괴한 뒤에도 다음 월드까지 scene graph를 보관하지 않는다.

## 빌드와 검증 범위

컴파일 참조는 설치된 **원본 Valheim 1.0.21** DLL이다. publicize를 적용하지 않았다. 새로운 비공개 접근은 Harmony 필드 주입/캐시된 FieldRef를 사용한다.

Harmony 컴파일 참조는 설치된 런타임과 같은 **HarmonyX 2.9.0**의 NuGet `netstandard2.0` 자산이다. 기존 net35 바이너리의 Emit 타입 전달과 netstandard2.1 컴파일 간 CS7069 충돌을 피한다. `IncludeAssets=compile`, `PrivateAssets=all`로 고정하며 게임의 Harmony DLL은 교체·동봉·병합하지 않았다. ServerSync만 기존 방식으로 병합한다.

- 클라이언트 원본 `assembly_valheim.dll` SHA-256: `9F959C0396EC4240D47FCBE5D0D062C428CC627244506DB5EA567F9D77B2B769`
- 전용 서버 원본 SHA-256: `648F3F8ED7B44C3D3CD612ACD782743D9E03AF7E60B7FE72D5827523E95505FD`
- 기존 보관 원본: `C:/Users/blizz/.codex/references/valheim/snapshots/client-b26249040-windows-x64-20261029T094619Z-depot-restored` 및 `dedicated-server-b26266951-windows-x64-20261029T094713Z-depot-restored`.

초기 도입 당시 `tests/SceneLifecycle/SceneLifecycle.csproj`의 상태 fixture 검사 **36개**가 통과했다. 당시에는 동일 프레임 예산 검사도 포함했다. 이후 예산 제거에 맞춰 해당 검사를 단일 호출 600개 처리, 같은 프레임 재호출, 전용 서버·클라이언트 로딩의 제한 없는 처리로 바꿨다. persistent/remote/owned temporary 구분, ghost, 교체 view/attachment, 재사용 UID, manager 교체, earmark wrap, enqueue/Destroy 예외와 재시도, 필터된 readiness 목록, 종료 참조 해제 검사도 유지한다. Unity/game API는 stub이므로 원본 게임 실행 검증과 구분한다.

[런타임 최적화 검사](../tests/RuntimeOptimizations/README.md)는 원본 DLL과 최종 병합 DLL에서 **513개 assertion 통과·exit 0**을 확인했다(2026-11-06). 거리/핫바/충돌 3곳·조리대·지지물의 IL 변환, 변경된 구조 거부, 실제 원본 private 필드 접근자의 읽기·쓰기, fade/audio 설치 조건과 반복음 객체 정체성을 확인했다. 이전 x86 standalone Mono의 종료 `0xC0000005`는 모드 없는 최소 재현으로 구형 MonoMod의 native layout 결함을 분리했고, 원본 DLL을 그대로 사용하는 x64 검사 호스트로 해결했다. 재현 명령·이전 실패 기록·실게임과의 차이는 해당 README와 [종합 진단](../../OverallPerformance/refer/mono-shutdown-diagnosis.md)에 있다.

[지지물 검사](../tests/SupportLookup/README.md)는 생산 소스를 링크한 fixture **40개** 및 원본 클라이언트·서버 metadata/IL 계약 **각 17개**가 정상 종료로 통과했다. 원래 계층 조회 유지, equality와 배열 변경, 지원하지 않는 IL 거부, GetCOM 계산값·조회 순서를 확인했다. 게임 내 native 실행과 구분한다.

실제 게임의 포탈·층 전환·사운드/렌더러 재시작, 호스트/전용 서버/크로스플레이 및 FPS·프레임 시간 개선량은 이번 작업에서 실행 검증하지 않았다. CLR/IL 검사와 Debug 빌드 성공은 이러한 실행 결과를 대신하지 않는다.

`dotnet build BlastedSwimmingTarredBugFix.sln -c Debug -p:DeployToGame=true`는 경고/오류 0개로 성공했다(2026-11-06). 최종 병합 DLL과 Steam `BepInEx/plugins/BlastedSwimmingTarredBugFix.dll`의 SHA-256은 모두 `9F609949433D955EA7C6580ACBC64BF6B1F60ABD5E80EDD449AD755DEAD43821`이다. Release 빌드·ZIP·버전 변경·업로드는 수행하지 않았다.

## 설정

현재 전체 설정은 `[Liquid] Enabled=true` **1개 섹션·1개 항목**이다. 서버 동기화를 유지하고 잠금은 코드에서 활성화한다. `Synchronization.LockConfiguration`과 `Liquid.BoundsPadding`은 더 이상 설정으로 등록하거나 읽지 않으며 내부 잠금 정책과 0.75m 상수를 사용한다. 기존 `Enabled=false`는 그대로 존중한다.

`Runtime.SceneRemovalsPerFrame`, `Runtime.DedicatedResourceCleanup`, `Runtime.ResourceCleanupMaxDelayMinutes`, `Runtime optimizations.IdleOneShotSounds`, `Runtime optimizations.TerrainReadyQueueCapacity`는 해당 동작과 함께 제거했다. 다른 런타임 수정·최적화는 자동 적용하며 이전 cfg의 미등록 항목은 읽지 않는다. ServerSync 라이브러리와 전송 형식·게임 저장 형식은 바꾸지 않았다. 동기화하는 설정 항목만 줄였다. BepInEx 패키지 의존성은 사용자 지정 기준인 `5.4.2360`이다.
