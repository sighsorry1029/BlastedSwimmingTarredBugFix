# 액체 활성화 설정 하나로 정리

2026-11-09. 사용자가 승인한 설정 단순화와 완료 지형 큐 확장 제거를 기록한다. 모드 버전과 ServerSync 라이브러리는 변경하지 않는다.

## 현재 설정

```ini
[Liquid]
Enabled = true
```

`Enabled`는 물·타르의 잘못 남은 상태 보호만 제어하며 전체 모드의 활성화 스위치는 아니다. 서버 동기화를 유지한다. 기존 cfg에 `Enabled=false`가 저장되어 있으면 그 값을 그대로 사용한다.

서버 잠금은 내장 ServerSync의 공개 `IsLocked=true` 정책으로 고정했다. `LockConfiguration`을 cfg나 숨겨진 고급 항목으로 등록하지 않는다. 기존 관리자 예외, 서버 설정 편집과 싱글플레이의 로컬 설정 편집 정책은 유지하며 ServerSync의 인증·동기화·전송 형식을 새로 구현하지 않는다.

## 고정하거나 제거한 동작

- `BoundsPadding`: 기존 기본 동작을 보존하는 내부 **0.75m** 상수로 고정했다. 액체 소스와 대상 경계의 여유에 사용한다. 실제 겹침을 다시 검사하는 별도 **0.35m** 상수는 그대로다. 1m로 올리는 변경이나 물리 판정 범위의 재설계는 포함하지 않는다.
- `TerrainReadyQueueCapacity`: 옵션과 확장 기능 전체를 제거했다. Blasted는 원본 작업 스레드의 완료 큐 **16개**를 변경하지 않는다. 기존 확장용 Harmony 패치, 작업 스레드 helper와 외부 패치 감시도 사용하지 않는다. 이는 기능을 32개로 고정하거나 UI에서만 숨기는 변경이 아니다.
- `LockConfiguration`: 사용자 항목은 제거하고 위의 고정 잠금 정책을 사용한다.

완료 큐 확장은 결과가 사용되기 전에 밀려나는 경우의 재생성을 줄일 수 있었지만 실제 게임에서의 이득은 측정하지 않았다. 이번 제거가 FPS를 높인다는 주장도 하지 않는다. [이전 구현·검증 기록](terrain-ready-queue.md)은 역사 자료로 보존한다.

지형 컴파일러 중복 정리, 무변경 눈 재빌드 생략, Heightmap 재빌드 조회, TTL 조회 공유와 그 밖의 자동 런타임 수정은 유지한다.

## 기존 cfg

제거한 `Synchronization.LockConfiguration`, `Liquid.BoundsPadding`, `Runtime optimizations.TerrainReadyQueueCapacity` 키가 기존 파일에 남아 있어도 등록하거나 읽지 않는다. 예전 `false` 또는 숫자 값으로 고정 정책이 바뀌지 않는다. cfg 전체를 삭제하거나 남은 `Liquid.Enabled` 값을 초기화할 필요는 없다.

## 검증과 로컬 배포

- `dotnet build BlastedSwimmingTarredBugFix.sln -c Debug -p:DeployToGame=true`: 경고 0개·오류 0개. ServerSync 병합 후 최종 DLL을 기본 Steam 게임 폴더의 `BepInEx/plugins/BlastedSwimmingTarredBugFix.dll`에 복사했다.
- [설정 격리 검사](../tests/Configuration/README.md)는 최종 병합 DLL과 원본 Valheim 1.0.21 클라이언트·전용 서버 입력에서 **각 30개** 통과했다. 실제 설정 등록·기존 cfg의 활성화 값 보존·삭제된 키 무시·숨겨진 잠금 항목 부재, 내장 ServerSync의 일반 클라이언트/관리자/로컬 권한과 접속 해제 후 로컬 값 복원을 확인했다.
- 기존 런타임 회귀 검사 **514개**가 통과했다. 결과는 [liquid-only-config-results.txt](../tests/RuntimeOptimizations/liquid-only-config-results.txt)에 있다. 모든 검사 프로세스가 x64 Mono 정상 runtime cleanup과 `NativeHostExit=0`으로 종료됐다.
- 최종 DLL에서 큐 확장 타입과 제거한 세 설정 문자열이 없고, 공개 `IsLocked` setter 호출과 고정 0.75/0.35 상수가 존재함을 확인했다. 지형 컴파일러 중복 정리·눈·Heightmap·TTL 모듈과 병합된 ServerSync도 유지된다.
- 출력/설치 DLL SHA-256은 `F2190E8060800A5DC1CCCCA086431F2F2870E98F8FC2D9C64DF2B6812DFC0913`로 일치한다. 내장 ServerSync 입력은 기존 `valheim-1.0.7-r1` SHA-256 `B4DD786997F4E90D770F09EF3E9D64154754FE7E8EDFB4841795751895B35846`을 유지했다.

원본 게임 DLL은 publicize하지 않았다. 설정 검사는 관리형 상태와 권한 경로를 격리해 실행했으며 실제 서버 접속·관리자 인증·Unity 액체 물리 동작을 실행한 것은 아니다. 실제 게임 실행·Release/ZIP·버전 변경·게시는 수행하지 않았다.
