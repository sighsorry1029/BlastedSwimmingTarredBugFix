# 좁은 물 입력 재사용 실험 — 이번 적용에서는 제외

2026-11-07. `WaterVolume.CalcWave`의 정규화 입력 재사용을 구현하고 원본 클라이언트·전용 서버 DLL로 검사했으나, 실제 전체 파도 계산에서 안정적인 비용 감소를 확인하지 못했다. **최종 Blasted에는 이 모듈, Harmony 패치 또는 `WaterWaveInputs` 설정을 넣지 않는다.** 실험 소스와 검사기는 `tests/WaterInputs`에만 보존한다. 현재 물 높이·부력·수영 판정은 이번 실험으로 바뀌지 않는다.

## 검사한 범위

Valheim 1.0.21 원본 Windows x64 클라이언트 Steam build 26249040와 전용 서버 26266951의 private `WaterVolume.CalcWave(Vector3, float, Vector4, float, float, float)`를 대상으로 했다. publicize하지 않았다. 원본 메타데이터의 private 필드/메서드는 캐시한 Harmony reflection과 테스트용 DynamicMethod에서 명시적으로 접근했다.

실험은 실제 전달된 `wind.x/z`의 정확한 IEEE 비트 두 쌍만 보관하고 방향 정규화와 접선 계산을 재사용한다. ±0을 구분하며 NaN/Infinity, 다른 스레드, null/빈 배열/alias, 관련 Normalize·magnitude·division·zero·constructor·sqrt Harmony 패치는 원본 블록으로 돌아간다. 원본 배열의 쓰기, 10회 `CreateWave`, 진폭·시간·깊이·풍속·파도식은 유지한다. 새 월드 캐시, 양자화, 전체 surface 결과 캐시, floaters/callback 생략은 구현하지 않았다.

초기 Normalize 호출 하나만 캐시하는 형태는 guard 비용 때문에 작은 단위 측정부터 약 7% 느려 제외했다. 초기 direction/tangent 블록을 함께 다루면 작은 단위에서는 유리했으나 전체 `CalcWave`에서는 차이가 사라졌다. 마지막으로 캐시·실행 중 guard 없이 배열 슬롯 주소만 지역적으로 재사용하는 IL 변형도 비교했다. 이 형태는 원본 Normalize 호출과 그 뒤의 direction 필드 재조회, alias일 때 X 쓰기 후 X 읽기를 남겼지만 안정적인 이득이 없었다. 이 변형 역시 테스트 코드에서만 남겨 두었다.

## 실제 전체 경로 측정

독립 Unity x64 Mono에서 원본 private `CalcWave`를 직접 호출한다. 워밍업 후 100,000회씩 5회 측정한 중앙값이며, 좌표·시간은 계속 바뀐다. 전체 10-wave 수학을 포함하며 최적화 대상 조각만 측정한 값이 아니다. 원본 → 두 입력 캐시 → 지역 주소 재사용 → 원본 순서로 비교했다. 아래는 별도 실험 DLL을 분리한 뒤의 결과이며 로그 원문은 테스트 폴더에 있다.

| 원본 | wind 패턴 | 원본 전/후 ms | 입력 캐시 ms | 지역 주소 재사용 ms |
| --- | --- | ---: | ---: | ---: |
| client | 고정 | 97.04 / 97.22 | 96.43 | 97.17 |
| client | 두 값 교대 | 98.02 / 98.28 | 97.52 | 98.64 |
| client | 매 호출 변경 | 98.55 / 98.29 | 99.95 | 98.95 |
| server | 고정 | 97.47 / 98.19 | 96.59 | 97.88 |
| server | 두 값 교대 | 98.38 / 98.02 | 98.74 | 98.61 |
| server | 매 호출 변경 | 98.57 / 98.41 | 100.69 | 101.30 |

고정 입력의 약 1% 미만 차이는 다른 반복에서 방향이 바뀌었다. 앞서 production 후보 DLL에 넣고 검사한 실행에서도 client 1.021/0.980/1.012배, server 1.105/1.011/1.019배로 안정적 개선이 없었다. 더 바쁜 실행은 원본 자체가 111~143ms까지 이동했다. 이 자료로 실제 게임 성능 향상을 주장할 수 없으며, 작은 잠재 이득 때문에 원본 경로에 cache·guard·계약 유지 부담을 추가하지 않는 것이 이번 선별 판단이다.

## 동작 검증과 한계

클라이언트와 서버에서 각각 **1,157개 검사 통과**, 재사용 경로 100,000회 managed allocation **0 bytes**, Mono 정리/종료 **exit 0**을 확인했다.

- 원본과 float 비트 단위의 결과·방향·접선 비교: 일반/무작위 입력, ±0, 작은 크기, 유한 overflow, NaN/Infinity와 여러 깊이·좌표·시간 조합.
- 초기 블록의 관련 instruction/필드/call 변경 및 블록 내부 분기 진입 거부. 불일치 시 받은 현재 IL을 그대로 유지.
- null/빈/alias 배열의 예외 종류와 부분 쓰기, miss/hit 모두 10회 파도 호출 전 배열 상태, CalcWave prefix 재진입.
- 기본값/비활성 설치/정지, 별도 스레드 fallback, 기존·지연 Normalize 계열 hook의 범위 제한. 외부 Harmony 패치는 해제하지 않는다.
- 원본 CalcWave와 관련 수학은 원본 DLL 그대로 실행한다. 엔진 없는 호스트에서 static 초기화만 가능하도록 `Shader.PropertyToID`를 테스트용 prefix로 대체했다. 따라서 Unity 물 volume/physics/world, 렌더링, 실제 게임·서버 플레이 성능을 실행한 검사가 아니다.

Standalone 로그의 `Shader.PropertyToID_Injected` unresolved 및 뒤따르는 Mono의 일반적인 “out of sync” 문구는 이 native 엔진 함수의 원본을 Harmony가 준비하는 과정에서 나온다. 테스트는 해당 함수가 실행되기 전에 fixture로 우회하며 끝까지 통과하고 정상 종료한다. 이 메시지를 실제 Valheim 런타임 오류 또는 모드 적용 성공의 증거로 해석하지 않는다.

이미 JIT된 Normalize 호출이 inline된 경우 late hook이 원본 caller에서도 즉시 관측되지 않을 수 있다. 검사에서는 guard가 재사용을 중단함을 먼저 확인한 뒤, 동일 CalcWave를 무해한 prefix로 재생성해 원본 호출이 hook을 실행함을 확인한다. 이 후보는 Harmony 바깥의 native detour·실행 중 DLL 교체·readonly 필드의 강제 변경을 일반적으로 검증하는 기능이 아니다.

지역 주소 재사용 변형은 비용 비교용 보조 후보이며 위 1,157개 전체 기능 검사 수는 두 입력 캐시 후보의 검사 수다. 어떤 형태도 production 적용 승인으로 간주하지 않는다.

## 재현 자료

- `tests/WaterInputs/Experimental/WaterWaveInputs.cs`: 보류한 후보의 전체 코드.
- `tests/WaterInputs/Experimental/WaterInputs.Experimental.csproj`: 실제 게임 원본을 참조하는 별도 실험 DLL. `BepInPlugin` 진입점과 배포 타깃 없음.
- `tests/WaterInputs/Program.cs`: 원본/private 접근, 동등성·부작용·IL 변형 검사, 실제 전체 경로 측정과 보조 지역 재사용 변형.
- `tests/WaterInputs/README.md`: 빌드·client/server 실행 명령.
- `tests/WaterInputs/client-results.txt`, `server-results.txt`: 위 결과 원문.

Production 프로젝트는 기존 `<Compile Remove="tests/**/*.cs" />`로 실험 소스를 제외한다. 실험 산출물은 game plugins로 복사하거나 배포 패키지에 넣지 않는다.
