# V13 — 독립 게임성 예산 분배기 (버전별 기술 이력)
> 이전 지형 생성기 실험 기록이다. 현재 게임은 PR #27의 방 생성기를 사용한다.

> 최신 계약 및 실측 결과: [V13 그래프 설계 마감 기록](V13_GRAPH_DESIGN_RECORD.md). 이 문서의 버전별 항목은 당시 구현을 보존한다. V13.8 PlanRoutes가 신규 기준이며, V13.5 Plan은 호환/회귀 계약이다.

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

## V13.4 — 전투 총량 보존 / 이동 최소 사용 (신규 Plan 계약)
- 총량 B=PerArea*N0*(N/N0)^p 유지. 선형 실험 정책 p=1. 전투 총량은 보존하고 이동 총량은 최대 사용량으로 해석한다. 기존 초기 Allocate API 계약은 변경하지 않는다.
- 역할 선정 후 이동 최소량 = TotalMovement/AreaCount * 역할별 MovementFactor. 이 값만 예약하고 잔여량은 폐기한다. CenterCombatMinimumFactor는 전체 전투 예산 밀도에 대한 중심 최소량 계수다(기존 절대 CenterCombatMinimum 대체). 실제 수치는 호출자 정책이며 테스트 값은 Normal=1, Combat=.2, Rest=.1, Special=.5, 중심 전투 최소 계수 1.25.
- 전투 가중치 = CenterWeight^roleScore * (1+StructuralWeight*(degree/maxDegree)^CombatConcentration), roleScore=Rest:-1, Normal:0, Combat:1, Special:2. Terminal은 0. 선호 상한은 NormalCombatLimit, RestCombatLimit, CenterCombatPreferredLimit, SpecialCombatPreferredLimit. 이 상한은 초과 가능하지만 CombatReference 및 예약된 이동량과 CombinedDifficultyLimit로부터 계산한 절대 상한은 유지한다.
- 중심 최소량 예약 후, 선호 상한까지 가중 water-filling. 남은 전투 예산은 같은 가중치와 남은 절대 수용량으로 한 번 더 분배. 절대 수용량 부족이면 실패/제한적 역할 재탐색. 이동 분배와 공동 복구는 제거. 후보당 최대 2회 분배 호출(0 예산은 0회). Level 1은 이제 선호 상한 초과 잔여 분배를 뜻한다.
- 사전 가지치기는 전체 전투 수용량만 강제한다. 이동 총량 자체의 초과는 실패가 아니다. 기존 GlobalMovementCapacity/GlobalJointMovementCapacity는 참고용 완화 수용량, JointRetried 및 후보 JointMovementCapacity는 이전 CSV 호환용(미사용). 실제 이동 최소량의 상한 및 총량 위반은 MovementCapacity.
- CombatRole 실패 시 완충 대안 슬롯을 건너뛰고 SkippedRecoverySlots에 기록한다. 기존 최대 시도 제한 유지.
- 사례/시도 CSV에 이동 사용/폐기량, 전투 1차/잔여량, 선호 상한 초과 지표 추가. 노드 CSV(v13-gameplay-plan-nodes.csv)에 역할/차수/예산/인접 ID 기록. 실패 사례는 최종 노드 계획 없음. 동일 메뉴의 이전 CSV 파일을 덮어쓰므로 기준 데이터 보관 필요.
- 테스트 수치, 절대 상한 유지, 이동 최소량 함수는 현재 독립 기능의 실험 계약이다. 생산 밸런스 및 물리 발판 생성 연결은 미확정. Unity 실행 검증은 별도로 필요.

## V13.5 — 최대 예약량 / 완충 보호 / 시작 방 후처리 (현재 Plan 계약)
- V13.4의 CenterCombatMinimumFactor와 절대 선호 상한 필드를 제거한다. 신규 역할별 NormalCombatMaxFactor, CenterCombatMaxFactor, RestCombatMaxFactor, SpecialCombatMaxFactor로 1차 최대 예약량을 TotalCombat/AreaCount * 계수로 계산한다. 최소 전투량을 강제로 예약하지 않는다. 테스트 계수는 일반 1.5, 중심 4, 완충 .3, 특수 8이며 생산 밸런스 미확정.
- 이동 최소량 및 미사용량 폐기는 그대로 유지. 전투 1차 분배는 상대 가중치와 최대 예약량 내에서 수행하고 잔여량은 동일 가중치와 실제 남은 절대 수용량으로 한 번 더 분배한다. 복합 난이도 및 CombatReference 상한 유지.
- 완충 노드만 예외적으로 1차 최대 예약량과 Distribution.RestCombatLimit의 최솟값을 2차에도 절대 전투 상한으로 적용한다. RestCombatOverflow는 비교용 필드이며 성공 시 항상 0. 전체 전투를 보존할 수 없는 실제 용량 충돌은 기존 제한적 재탐색/실패로 반환한다.
- Plan(..., isStart:true) 또는 Plan(graph, policies, type, isStart, ...)에서 시작 방의 정상 분배 검증을 마친 후 CombatBudget만 0으로 만든다. 역할, 이동, 시도 기록은 유지한다. TotalCombat 및 Primary/Redistributed는 후처리 전 기준, FinalCombatBudget 및 RemovedCombatBudget은 후처리 회계. 성공 시 FinalCombatBudget + RemovedCombatBudget = TotalCombat. 시작 방 이외의 제거 금지. 기존 Plan(graph, policy, exceptions...) 호출은 기본 일반 방 처리이므로 시작 방 호출자가 isStart를 전달해야 한다. 하위 실현기는 역할만으로 적을 생성하지 않고 최종 CombatBudget을 읽어야 한다.
- StartFixture는 CommonFixture와 같은 양수 예산 정책으로 동일한 분배 후 전투 제거를 검증한다(이전 0/0과 직접적인 성능 비교 시 주의). 사례 CSV에 isStart, finalCombat, removedCombat을 추가한다. 노드 CSV는 최종 예산, 시도 CSV는 후처리 전 분배를 기록한다.
- 단일 특수 Area(24/12), 완충 보호 잔여 재분배, 동일 가중치 잔여 분배, 절대 용량 실패, 시작 방 이동/역할 보존을 경계 테스트에 추가/교체. 모든 Area가 강제 특수 중심이면 실패 후 동일 역할 탐색을 반복하지 않는다. 후보당 분배 호출 최대 2회 유지.
- 초기 Allocate API와 물리 지형/발판/인게임 연결은 변경하지 않는다. Unity 실제 실행은 별도 검증 필요.

## V13.6 — 방 규모 및 전투 구성 (독립 진입점)
- RoomV13CompositionPlanner.Generate(topology, doors, baseExtra, seed, type, isStart, budgetPolicies, compositionPolicy, hubDegree)에서 구조적 최소 Area + 적용 기본 추가량 + 시드 기반 정수 보너스를 계산하고 기존 RoomV12GraphGenerator에 전달한다. MaxAreas가 구조 최소보다 작으면 잘못된 정책으로 거부. 상한에서는 기본 추가량을 먼저 확보한 후 보너스를 줄인다. 보스는 사전 제작 대상(AuthoredBoss=true, Graph/Plan=null)이며 생성 및 정책 조회 없이 반환. typed Plan의 boss도 NotApplicable. 보스 로더 자체는 범위 밖.
- 난이도와 구성 분리. ChooseLayout: N=1~2 비집중, 3~5 비집중/분리, 6~9 집중 추가, 10 이상 혼합 추가. 크기별 확률표는 100/0/0/0, 40/60/0/0, 15/40/45/0, 5/25/50/20, 5/15/35/45(15+), 순서 비집중/분리/집중/혼합. caller multiplier 및 hub(집중×1.5/혼합×1.25) 적용 후 seeded draw. 보상 비집중, Elite 특수 집중 및 최대 차수 Area 한 개 필수(동점 seed), 시작은 일반 선택 후 기존 전투 제거. 0 Area는 비집중. 수치는 실험.
- 중심 최대 목표: 비집중 0, 집중 1, 분리 max(2,round(.3N)), 혼합 max(2,round(.2N)), 특수 forced+floor(N/8), 실제 N으로 제한. 강제 특수는 유지. 중심 인접 금지; 분리는 비허브 우선, 집중/혼합/특수는 허브 우선. 혼합의 첫 중심 ID를 진단하며 별도 주/보조 예산 가중치는 아직 없다. 적합 후보가 부족하면 생략하고 전체 전투 예산과 기존 가중치 유지(통합 보정 없음). Legacy 진입점도 선택 개수 미달을 허용. 실제 필수 제약 실패에만 제한적 후보 재탐색, 목표 이상 추가 금지.
- 완충 목표는 실제 중심 수 및 ceil(N×ratio) 중 큰 값(남은 Area 수로 제한), 집중 .6, 분리 .3, 혼합 .4, 특수 .5. 우선 직접 인접 중심 커버, 이후 다중 출발 BFS 거리 우선으로 추가. 선택적 완충 전환 시 V13.5 절대 전투 수용량 및 최소 이동 합계 확인, 불가능한 전환 생략. 완충의 최종 상한/시작 후처리/기존 두 번의 분배 계약 변경 없음. 중심 부족 및 완충 부족은 그 자체로 실패가 아님; RequireRest 등 명시 필수 조건은 유지.
- 실험 정책은 Editor fixture: Start/Common 기본 추가 최대12, bonus0; Hard +2..4, Elite +1..2, Reward 기본 추가 최대2/bonus0, MaxAreas24. Hard 구성 가중치 비집중×.4, 분리/혼합×1.5. 다른 정책은 기본 배수 1. 크기와 예산 밀도의 동시 증가는 별도 평가 필요.
- 기존 batch 메뉴/CSV 유지(legacy 회귀), 신규 PatchNote/Diagnostics/Run v13 room composition batch에서 8,960 구성 사례 및 경계 테스트. Library/PatchNote/v13-room-composition-{cases,attempts,nodes}.csv: baseExtra 포함 복합 키, 크기 회계, layout, 목표/실제/생략 중심, 완충 목표/수용량 가지치기, 개별/전체 시간 및 예산. 그래프 검증/반복 결정성/예산 회계/역할/상한/시도 제한 검사. Unity 실행 및 밸런스 실측은 별도 필요. 기존 공간 생성, 인게임 호출 및 보스 프리팹은 변경하지 않음.

## V13.7 — 루트 기반 논리 그래프 (동일 v13/6-room-composition 브랜치)
- 신규 RoomV12GraphGenerator.GenerateRoutes(topology,doors,seed,RoomV12RouteLengthPolicy,hubDegree): Area 총량을 외부에서 정하지 않는다. Main/Radial/Branch/Connector/Cycle별 권장 추가 또는 내부 Area 수를 seeded stochastic rounding + triangular jitter(-1,0,+1)로 표본화. 최소 길이를 보존하며 전체 상한에서 seed 순서 round-robin으로 추가량을 절삭한다. Chord는 마지막에 종속 산정. 난이도는 호출자 정책을 통해 길이에 반영되며 별도 추가 노드 보너스는 없다.
- 기존 Generate 및 schema 1 검증 유지. 새 schema 2에는 Routes, 각 route의 ordered NodeIds/Closed/Kind/Segments, segment의 PreferredAreas/MinimumAreas/SampledAreas/AddedAreaIds/NodeIds, 노드 RouteIds/IsHub/IsIntersection, GrowthRootId 추가. ActualAreas는 segment가 새로 소유한 Area 수(공유 중심 제외). 공유 노드는 ID 하나만 가지며 교차점의 복수 RouteIds가 양방향으로 검증된다. 기존 Growth는 생성 순서/의존성, Route는 구조적 의미. schema 2 Growth replay는 GrowthRootId에서 시작하고 EntryId와 분리 가능.
- Separate 단일 Main(문 사이 segment); Convergence 중심 Seed 후 모든 radial arm 생장; Branching 중심 Seed, connector에서 두 번째 중심 생성 후 두 중심에서 branch 생장; Ring 단일 closed Cycle; ChordedRing cycle + Shortcut, 공유 교차점 2개. Ring의 문 사이 최소 Area 1, ChordedRing은 세 문에서 strict shortcut 확보를 위해 외곽 Area 추가 1 강제. 더 작은 cap은 명시 오류. Chord endpoints는 seeded Area 한 개와 외곽 최단거리 최대인 Area(동점 순서), shortEdges=min(two outer arc edge counts). chord interior=max(1,round(ChordProduct/(shortEdges-1)))에서 shortEdges-2와 남은 cap으로 제한. 논리적 간선 거리 기준으로 엄격히 짧으며 물리 거리는 미검증.
- RoomV13CompositionPlanner.GenerateRoutes: boss bypass, Elite는 최소 한 Area, 기존 ChooseLayout/Plan에 연결. 신규 route graph의 긴 경로/복수 경로/공유 중심에 따라 구성 확률 보정; 비인접 Area pair가 없으면 분리/혼합 제외. 분리형은 비허브/독립 루트 우선, 다른 유형은 교차 중심 우선; 기존 완충/분배기/수치 정책 유지. 기존 Generate(baseExtra) 및 legacy 회귀용 bonus 필드는 호환용으로만 남음.
- Editor 실험 권장 길이 (Main,Radial,Branch,Connector,Cycle): Start/Common (2,2,2,2,2), Hard (2.8,2.6,2.6,3,2.8), Elite (2,2.4,2.4,2,2), Reward (1,1,1,1,1). ChordProduct=12, MaxAreas=24. 실제 밸런스 미확정.
- 신규 PatchNote/Diagnostics/Run v13 route composition batch: 지원 topology/doors 0..6 × seed 0..63 × 5 fixtures = 8960 cases, 경계 및 결정성/route coverage/공유 노드/상한/회계/시작 보스 검사. CSV Library/PatchNote/v13-route-composition-{cases,routes,nodes,attempts}.csv. 기존 두 batch 메뉴 유지. Unity 및 물리 생성 연동은 별도 검증 대상; 기존 preview/runtime 경로는 변경하지 않음.

## V13.8 — 루트 기반 전투 배치 및 방 단위 난이도 분포
- 동일 브랜치. V13.7 그래프 생성, 길이 정책, ChooseLayout, 기존 Plan/Generate 및 예산 allocator를 보존한다. GenerateRoutes 기본은 PlanRoutes, routeGameplay:false로 V13.7 비교. 물리/런타임 및 적 배치는 미변경.
- 전투 후보: 강제 Special 우선, 선택 대상은 Area만. 최대 SelectionVariants(기본 4, 최대 8) 개의 유한 greedy 후보를 만들고 실제 중심 수, 주 중심의 공유 루트 수(분리형 제외), 커버 루트 수, 중심 간 최소 그래프 거리를 비교한다. 최소 충돌 첫 후보는 P3 양 끝 배치를 보장; 이후 루트 새 소속, 거리, 후보 차단 수, 시드 순으로 선택. 일반 그래프의 최대 독립집합 최적해 보장은 없다. 후보 수와 실제 allocation 시도 수는 별도.
- 완충: 각 중심에 직접 인접한 Area 우선(공유 완충 가능), 루트상 각 방향에서 첫 일반 Area 후보, 이후 같은 루트 거리/그래프 거리/seed. 기존 RestTarget 유지. 전투 예산을 먼저 확정하지 않으므로 전투 수용량을 이유로 완충을 제거하지 않는다. RequireRest 위반 및 이동 불가능은 명시 실패.
- 거리: ordered route에서 양방향 스캔, Cycle wraparound, 공유 노드 min, 중심 없는 루트는 graph BFS fallback. 교차 노드는 한 번만 계산. 이동 총량 공식 유지; Normal 이동 목표만 중심 근처에서 NearMovementFactor(기본 .8)~1로 조절, Rest/Combat/Special 기존 factor 유지. 실제 사용량은 allowance 이하. 이동 수용 불가 시 실패.
- Combat 역할 목표 가중치 기본: diffuse .9, normal .6, concentrated normal .25, rest .08, center 3.2, concentrated center 4, mixed primary 4 / secondary 2.2, special 5. Normal(비 diffuse)에 route distance 기반 NearCombatFactor(.75)~1 적용. TransitionDistance=3. M=sum(weights), scale=CombatPerArea*(M/ReferenceAreaCount)^(CombatExponent-1), requested=sum(scale*weights), 0 mass/per -> zero. 동일 강도 중심은 exponent=1일 때 방 크기와 무관.
- 노드 envelope=min(absolute combat reference/combined cap after movement/rest absolute, 1.15*desired, scale*CombatMaxFactor(role)). Mixed secondary cap <= .75*min(primary desired,primary envelope). Background cap <= .5*weakest center floor. All hard; never spill. Feasible room total=min(requested,sum(envelopes)), unassigned=requested-feasible 기록; 물리 적 배치 비용으로 간주하지 않는다. 기존 Water-Filling으로 단 한 번 전체 방 분배. Start는 동일 plan 후 combat zero, Boss bypass 유지.
- 신규 editor menu PatchNote/Diagnostics/Run v13 route gameplay batch. V13.7 동일 8960 seeds/fixtures/graphs/layout, 매 케이스 V13.7 비교. P3, 집중형 중심 목표 길이 불변, 혼합 위계, Start, saturation, zero 경계 검증. Library/PatchNote/v13-route-gameplay-{cases,routes,nodes,attempts,comparison,profiles}.csv. comparison은 Start의 primary share=0(전투 제거 후); profiles는 제거 전 목표/상한과 제거 후 실제를 구별. 기존 route composition 및 legacy 메뉴 유지. 정책 계수는 실험값, Unity 실행 및 물리 연동 별도.

## V13.8 그래프 설계 마감 및 V13.9 인계 (2026-12-17)
최신 논리 그래프/게임성 계획 계약, 실제 Unity 진단 CSV 재집계, 이전 버전의 설계 변경 이유, 영역 설계 재개 절차는 [V13_GRAPH_DESIGN_RECORD.md](V13_GRAPH_DESIGN_RECORD.md)를 기준으로 한다. 기존 방 생성 및 물리 미리보기/런타임의 동작은 아직 V13.8로 교체되지 않았다. 아래 이력의 '미검증' 문구는 작성 당시 상태이며, 최신 논리 진단 결과는 마감 문서에서 확인한다.
