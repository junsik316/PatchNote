# V13 — 독립 게임성 예산 분배기 (초기 구현)

## 계약
- 입력: 기존 `RoomV12Graph` (생성 및 검증 책임은 기존 기능), 전체 전투/이동 예산, 호출자가 구성한 `RoomV13BudgetProfile`, 선택적인 특수 Area ID 및 예외 정책.
- 출력: 성공 시 모든 노드 ID에 대응하는 전투/이동 예산(double). 실패 시 빈 예산 배열과 상태/진단. 물리 좌표 미사용.
- 기존 그래프의 Area는 향후 전투 공간 소유 단위다. 현재 구현에서는 Area만 예산을 소유하고 Start/Door/Reward 노드의 예산은 0이다. 간선 예산은 별도 설계가 필요하다.
- 기존 V13 브랜치의 RoomBudget/Budget/MainBudget/FieldBudget은 지형 구성 계약이므로 그대로 보존한다. 이동 예산과 자동 환산하지 않는다.

## 알고리즘
1. 연결 차수 임계값 이상의 Area와 명시적 특수 Area를 전투 중심으로 취급한다.
2. 인접한 비중심 Area를 완충 후보로 두고 두 예산의 상한을 적용한다. 중심끼리 인접하거나 완충 후보가 없는 경우 진단만 반환한다. 그래프/경로 변경은 하지 않는다.
3. 차수의 alpha 거듭제곱 가중치로 전투 예산을 상한 내에서 water-filling 분배한다.
4. c=C/CombatReference, T=CombinedDifficultyLimit일 때 이동 상한은 MovementReference*min(1,max(0,T-c))와 역할별 상한의 최솟값이다. 가중치는 (max(0,T-c)/T)^beta이다. 일반 T=1이면 앞서 논의한 (1-c)^beta와 같다. 별도 비선형 체감 난이도 모델은 미적용.
5. 같은 water-filling으로 이동을 분배한다. 특수 노드는 호출자가 지정하고 별도 T 및 중심 이동 상한으로 완화할 수 있다.
6. 전체 예산의 보존(상대 오차 1e-9), 비음수성, 상한을 만족해야 성공한다. 복잡도 O(V log V+E), 추가 공간 O(V).

## 방 정책 및 미확정 사항
- `RoomV13BudgetProfiles.Select(MapTree.NodeType, isStart)`는 기존 방 유형을 사용한다. 시작방은 기존 enum에 없으므로 별도 플래그를 명시한다.
- 방별 기본 예산 및 프로파일 수치는 아직 결정하지 않았으므로 생산 기본값을 제공하지 않는다. 테스트 값은 예시다.
- 순차 분배 이후 이동 수용량이 부족하면 MovementReallocationRequired로 반환한다. 이는 전역 해 부재 판정이 아니다. 공동 재탐색 및 종합 평가 함수는 별도 확정 후 구현한다.
- 고차수 중심 외에 실제 전투 예산 크기로 중심을 추가하는 정책, 진행 경로마다 완충 보장, 간선 예산, 엘리트 노드 선택, 하위 실현기 연결은 미확정/미구현이다.
- 이 모듈은 V13의 독립 기능이다. 기존 미리보기/런타임 호출은 변경하지 않았으며 추후 호출자가 정책과 총량을 전달하는 통합 계약이 필요하다.
- Unity Editor 메뉴 PatchNote/Diagnostics/Run v13 gameplay budget checks에 검증 코드를 추가했다. Unity 컴파일 및 실제 실행은 미검증이다.

## V13.3 — 방 예산, 역할 선정 및 제한적 복구 (실험 구현)
- 기존 Allocate API 및 공간 생성 계약 유지. 신규 진입점 RoomV13GameplayPlanner.Plan(graph, policy, optional exceptions). RoomV13RoomBudgetPolicies에서 실제 방 타입별 정책을 선택한다. Area 수 기반 B=PerArea*N0*(N/N0)^p. N=0이면 0. 정책값은 호출자 소유, 기본 밸런스 미확정.
- 전투 중심 목표는 round(N*CenterDensity), 명시적 특수 노드는 우선 예약. 목표 개수 조정은 CenterCountTolerance 범위에서만 허용. 전투 예산 0이면 일반 전투 중심 목표 0. 일반 노드 전투 상한과 중심 최소 예산으로 국소 강도 제어.
- 역할 후보: 고차수 우선, 시드 기반 동점, 인접 중심을 먼저 피하는 선형 인접 탐색. 완충 후보는 중심별 인접 Area에서 공유 가능한 후보 우선. RequireRest/RequireSeparatedCenters 하드 정책. 경로별 완충 보장은 아직 없음.
- 순서: 역할 선정 -> 전투 최소량 예약 -> 개별/공동 수용량 검사 -> 가중 water-filling. 공동 수용량은 정규화 선형 제약에서 정확히 계산한다. 순차 배분으로 이동 여유가 부족하면 이동 수용량을 감소시키지 않는 전투 여유부터 분배하는 1회 복구. 전체 예산, 상한, 그래프 변경 금지.
- 후보 탐색: 정상(0), 같은 역할의 공동 재분배(1), 완충 대안(2), 중심 대안(3), 개수 조정(4), 최종 실패(5). 후보당 최대 4번의 water-filling 호출; 중복도 생성 시도로 기록하되 분배하지 않는다. MaxAttempts 필수 입력 1..64, 테스트 8. 최대 2개 완충 대안, 2개 중심 대안, 이후 허용 개수 범위 내 각 개수 한 번. 제한된 휴리스틱이므로 CandidateExhausted/SearchLimitExceeded는 전체 문제에 해가 없다는 증명이 아니다. 시간 기반 중단은 재현성을 위해 사용하지 않는다.
- Plan 결과에 시도 횟수, 분배 연산 횟수, 성공 복구 수준, 마지막 실패, 제한 도달 여부, 소요시간, 후보별 역할/실패/수용량/공동 재분배 여부를 포함한다. 실패 시 유효하지 않은 부분 계획을 반환하지 않는다.
- Editor 메뉴 PatchNote/Diagnostics/Run v13 gameplay plan batch. 기존 생성기를 사용한 topology/doors/area/seed/5개 가상 방 정책별 검사, 시도 횟수 히스토그램, 평균/p95/최대 ms 및 실패 단계 집계. Library/PatchNote/v13-gameplay-plan-cases.csv, v13-gameplay-plan-attempts.csv로 사례와 후보별 기록을 분리한다. 3회 초과는 진단용 분류, 8회 상한은 테스트 설정일 뿐 확정 게임 설정이 아니다.
- 구현 범위: 독립 계획기와 Editor 진단. 기존 미리보기 및 인게임, 물리 발판 생성에는 아직 연결하지 않았다. Unity 컴파일/실행 및 실측 시간은 미검증. 앞선 절의 내용은 기존 Allocate API에 해당한다.

### 사전 가지치기 및 진단 보강
- 역할별 제약을 완화한 전체 수용량과 공동 수용량을 먼저 검사한다. 완화된 문제에서도 불가능하면 GlobalBudgetInfeasible(시도 0회, 분배 0회)로 종료한다. 이는 현재 총량 및 명시된 예외 정책을 고정했을 때의 판정이다.
- 결과에 전체 완화 수용량 및 FailureLevel(-1 성공, 5 실패)을 추가했다. 중복 후보가 마지막 실패 원인을 덮지 않으며, 모든 후보는 trace에 기록한다. EliteFixture는 최대 차수 Area를 명시적 특수 노드로 지정하는 테스트용 예외 정책을 사용한다. 생산 정책은 변경하지 않았다.
