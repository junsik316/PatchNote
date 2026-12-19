# PatchNote V13 — 논리 그래프 및 게임성 설계 마감 기록
> 이전 지형 생성기 실험 기록이다. 현재 게임은 PR #27의 방 생성기를 사용한다.

- 기준일: 2026-12-17
- 저장소: junsik316/PatchNote
- 기준 구현: V13.8 b4b81e518674f78947fd395087cb572d6afe7d49, 사용자 Editor 변수명 수정 40320c426b89522074c9f1b0daa75076ed4cbc6b 포함.
- 범위: V13.1–V13.8 작업의 설계 판단, 계약, 수식, 구현 및 Unity Editor 진단, V13.9 인계. 이 문서가 최신 논리 설계 기준이다. 정식 런타임 릴리스/물리 생성 완료는 아니다.
- 상세 과거 기술 이력: [V13_GAMEPLAY_BUDGET.md](V13_GAMEPLAY_BUDGET.md), [V12_DEVELOPMENT_RECORD.md](V12_DEVELOPMENT_RECORD.md).

## 1. 설계 배경 및 원칙

V11의 공간 선결정 후 연결 방식은 실제 이동 가능성 검증에서 큰 실패가 발생했다. V12는 실제 지형을 생장시켜 연결성을 확보하는 방향으로 전환했지만, 방 전체 구조, 영역 규모, 개별 지형의 모양과 게임성 비용이 강하게 결합되어 있었다. V13은 알고리즘을 독립 기능으로 분리한다.

- 구성 계층은 개별 지형 → 영역(Area) → 방이다. 논리 그래프는 방의 공간적 관계 및 게임성 소유 단위를 설명한다. 생성 순서는 이 소유 계층과 같을 필요가 없다.
- 공간 구조 체계: 논리 연결/루트 → 영역의 공간 요구/형태 → 실제 지형/물리 연결 → 방의 공간 통합. 게임성 구성 체계: 방 유형/전투 구성 → 영역 역할 → 목표 전투/이동 강도 → 물리 공간에서의 실현. 서로 독립적인 계약으로 연결한다.
- 각 함수는 다른 알고리즘이 명시된 계약을 충족한다고 가정하고 목적, 입력/출력, 좌표 및 단위, 수학 모델, 평가, 탐색 범위, 예외, 검증을 정의한다. 상위 계약 변경이 필요하면 전체 아키텍처 변경으로 표시한다.
- 공간 구조의 특성을 살리기 위해 그래프마다 필요한 길이를 확보한다. 전체 노드 개수를 고정하거나, 난이도별 의미 없는 추가 노드 보너스를 주지 않는다.
- 하나의 Area는 하나의 게임성 예산 소유자다. 여러 Route 소속은 구조 정보이며 예산을 중복 소유하지 않는다. 문/Start/Reward는 Terminal(예산 0).
- 루트는 게임성을 배치하는 구조적 기준이지 별도의 예산 장부가 아니다. 방 전체의 예산 분배를 유지한다.
- 난이도 정책과 구성 유형은 별개다. Hard는 누적 부담, Elite는 국소 전투 강도를 지향한다. 수치는 진단용 실험 정책이며 최종 밸런스는 미정이다.
- 예산은 하위 실현기의 목표 강도이지 적 수/비용 합의 강제 소비량이 아니다. 물리 지형 비용과 자동 환산하지 않는다.
- 결정론적 seed, 유한 탐색, 명시 실패, 성공한 출력만 전달, 회귀 비교를 기본으로 한다. 근거 없이 예외/복구를 계속 덧붙이지 않는다.

## 2. 개발 이력과 결정 이유

| 버전 | 주요 변경 및 이유 |
|---|---|
| V13.1 | 영역 우선 물리 preview 실험. RegionFirst 이동 목표를 1+Degree로 분리, 전체 영역 지형의 충돌/간격 사전 필터, chord 성장 목록 복사. 기존 물리 생성의 일부이며 신규 Route schema의 물리 연동은 아님. |
| V13.2 | 전투/이동 예산 독립 분배기. 차수 기반 전투 가중치, 정규화 복합 상한, 이동 억제, bounded water-filling. 지형 비용 유지. |
| V13.3 | 방 총량, 역할, 중심/완충 선정 및 유한 복구 계획기. 전역 완화 수용량 가지치기, 진단 CSV. |
| V13.4 | 전투 총량 보존, 이동은 사용 상한으로 해석. 최소 이동 예약 후 잔여 폐기, 전투 최대 두 번 분배, 공동 재분배 제거. |
| V13.5 | 중심 최소 전투량 제거, 역할별 1차 선호 최대량 및 완충의 양 단계 하드 상한. 시작 방은 정상 계획 후 전투만 제거. |
| V13.6 | 방 난이도와 전투 구성 유형 분리. 당시 구조 최소+baseExtra+bonus로 규모 결정. 중심 부족은 생략 허용, 완충 비율/용량 검사. Boss 사전 제작 예외. |
| V13.7 | 루트별 권장 길이로 규모 결정(별도 bonus 제거), Route/Segment/복수 소속/GrowthRoot 추가. 성형 중심부터 생장, Branching 중심 연결 길이, ChordedRing 외곽-지름길 관계. 기존 노드 기반 게임성 보정은 남김. |
| V13.8 | V13.7 그래프 고정. 루트 기반 전투 배치/완충/주보조 위계, 역할·거리 기반 목표 강도, 그 합으로 방 전투 요구량 산정, 하드 envelope 안에서 한 번 분배. 일반 영역으로 강제 잔여 유출 금지. |

주요 커밋: V13.1 [bec1c88](https://github.com/junsik316/PatchNote/commit/bec1c88f2ed99d16b64b3431dfe77260325cdcf4), V13.2 1e8be143, V13.3 35b26e75, V13.4 29a2eb5e, V13.5 ad279c1b, V13.6 111aec3e / d032f798, V13.7 59dd9a88, V13.8 b4b81e51 / 40320c42. (커밋 ID는 Git에서 조회 가능.)

V13.7에서 공간의 증가가 전투 예산 증가로 이어져 집중형의 중심 점유율이 낮아졌다. 노드 규모를 다시 축소하는 대신 게임성 엔진을 루트에 맞추었다. 별도 루트별 예산 장부를 도입하는 안은 불필요한 복잡성 때문에 채택하지 않았다. V13.8 이후 명시적 Rest 인접률 하락만을 이유로 재선정하지 않기로 결정했다.

## 3. 현재 모듈과 데이터 계약

| 파일 / 진입점 | 책임 |
|---|---|
| Assets/Scripts/RoomV12GraphGenerator.cs / GenerateRoutes(topology, doors, seed, policy, hubDegree) | Route schema 2 논리 그래프 생성 및 검증 |
| RoomV12GraphGenerator.Generate(topology, doors, areas, seed, hubDegree) | 기존 고정 Area 수 schema 1 회귀/호환 |
| Assets/Scripts/RoomV13GameplayPlanner.cs / RoomV13CompositionPlanner.GenerateRoutes(...) | 방 정책 선택, 그래프, layout 및 게임성 계획을 연결. 기본 routeGameplay:true; false는 V13.7 대조군 |
| RoomV13CompositionPlanner.Generate(..., baseExtra, ...) | V13.6 호환, 신규 진입점에서는 bonus/baseExtra 미사용 |
| RoomV13GameplayPlanner.PlanRoutes(graph, policy, exceptionNodes, ex, isStart, layout) | 그래프 읽기 전용. 영역 배치, 목표 강도, 전체 요구/실현 가능량, 최종 노드 예산 |
| RoomV13GameplayPlanner.Plan(...) | V13.3–7 기존 알고리즘 회귀 계약 |
| Assets/Scripts/RoomV13BudgetAllocator.cs / Distribute | 상한 및 양의 가중치 기반 수치 water-filling; 기존 Allocate API도 유지 |
| Assets/Editor/RoomV13GameplayPlanChecks.cs | 순수 논리/게임성 진단, CSV 및 경계 테스트 |

```mermaid
flowchart TD
 A[방 유형/토폴로지/문/seed/정책] --> B[GenerateRoutes]
 B --> C[ChooseLayout]
 C --> D[PlanRoutes: 전투 중심/완충]
 D --> E[루트 거리/목표 강도/상한]
 E --> F[방 전체 실현 가능 예산]
 F --> G[Water-filling]
 G --> H[Area별 최종 C/M]
 B --> I[V13.9 영역 설계 입력]
 H --> I
 I --> J[물리 지형/영역 배치 및 검증: 후속]
 J --> K[상대적 적 배치: 후속]
```

### 3.1 논리 그래프 schema 2

- RoomV12Graph: Version=2, Seed, EntryId, GrowthRootId, DoorCount, AreaCount, RewardCount, HubDegree, Topology, Nodes, Edges, Routes, Growth, OuterShortestEdges, ShortcutEdges.
- RoomV12Node: dense Id, Seed, Type(Start/Door/Area/Reward), Degree, DoorIndex, RouteIds, IsHub(Area 차수≥3), IsIntersection(RouteIds.Count>1). 교차는 위상적 공유이지 물리적 교차각이 아님.
- RoomV12Route: Id, Kind(Main/Radial/Branch/Connector/Cycle/Shortcut), Closed, 순서 있는 NodeIds, Segments. 닫힌 루트는 첫 노드를 끝에 반복하지 않고 마지막-첫 간선으로 폐쇄.
- RoomV12RouteSegment: ordered NodeIds(끝점 포함), AddedAreaIds(새 Area, 공유/핵심 허브 제외), PreferredAreas, MinimumAreas, SampledAreas, ActualAreas=AddedAreaIds.Count. Segment의 길이는 물리 m나 간선 수와 다름.
- RoomV12Growth: Kind(Seed/Extend/Branch/Join), ordered NodeIds, DependencyStepIds. 첫 Seed는 schema 1 EntryId, schema 2 GrowthRootId. EntryId는 플레이어 진입점. 생장 시작과 실제 진입은 동일할 필요 없음.
- Edge는 필수 무방향 논리 연결. 논리 ID와 seed는 결정론적. 실제 물리 연결/좌표/포트는 이 단계의 출력이 아니다.

### 3.2 토폴로지/최소 구조

| 유형 | 지원 문 개수 | 기존 구조 최소 Area | 신규 루트 |
|---|---:|---:|---|
| Separate | 0 이상 | 0(문 0), 아니면 1 | Main 한 개, 문 사이 segment |
| Convergence(성형) | 1 이상 | 1 | 중심 Seed, Radial arms; hubDegree=max(3,terminals,caller hubDegree) |
| Branching | 1 이상 | 2 | 첫 중심, Connector로 두 번째 중심, Branch arms; 외부 팔 수 max(4,terminals) |
| Ring | 2 이상 | doors | 폐쇄 Cycle, 문 사이 최소 1 Area |
| ChordedRing | 3 이상 | doors+1 | Cycle + Shortcut, 두 공유 Area; 문 3개면 strict chord 위해 외곽 Area 1 추가 |

문 0/1이면 Start가 존재, 문 2 이상이면 Door 0이 EntryId. 성형/분기에서 남는 말단은 Reward. Branching의 첫 허브에는 두 외부 팔, 두 번째 허브에는 나머지 외부 팔을 배정한다. 별도 보너스 없이 각 루트가 자체 길이를 얻는다.

### 3.3 루트 길이 및 생성

RoomV12RouteLengthPolicy의 Main/Radial/Branch/Connector/Cycle은 세부 구간당 추가/내부 Area 권장수. seed 기반 확률적 정수화 후 -1/0/+1(25/50/25%) jitter, 구조적 최소 clamp. 공유 중심과 chord 최소를 예약하고, 전역 MaxAreas 내에서 seeded round-robin으로 각 구간의 sampled 목표까지 채운다. 최대 4096 Area/door 계약; Elite RequireArea=true; 상한이 최소 미만이면 명시적 인자 오류. 실제 크기는 고유 Area 수다.

Chord: 외곽 루트를 먼저 생장하고 seed로 외곽 Area a 선택, 외곽 최단거리 최대인 Area b 선택. d=min(외곽 두 호의 간선 수). 내부 Area 목표 = max(1,round(ChordProduct/(d-1))), 실제 = min(목표,d-2,남은 상한). d≥3이고 shortcutEdges=실제+1<d. 제약 때문에 작은 d에서는 순수 반비례가 아니다. 물리 거리/생성 가능성 향상은 미검증이다.

검증: 노드/간선 seed/ID/차수/door/보상/entry, 연결 및 cycle rank(0/1/2), hub 수, Growth replay/의존성/모든 노드·간선 도입 1회, Route 순서·닫힘·간선 커버, 양방향 RouteIds, segment별 AddedAreaIds 중복 및 전체 Area 회계, chord endpoints 및 strict 간선 거리. Terminal은 지형으로 실현될 때도 별도 공간/포트 계약이 필요하다.

## 4. 게임성 구성

### 4.1 방 유형 및 layout

Start는 Common과 동일하게 정상 계획한 후 최종 CombatBudget만 0으로 제거(역할/이동 유지). Reward는 Diffuse, Elite는 Specialized(최대 차수 Area 하나를 Special로 강제, seed 동점), Boss는 사전 제작 방으로 AuthoredBoss=true/Graph=null/Plan=null, 직접 Plan에서는 NotApplicable. 보스 승리 후 다음 스테이지 전환이라는 설계 의도만 확정; 로더/런타임은 이번 범위 아님. Hard는 더 긴 경로 및 높은 전투 밀도, Elite는 국소 강도 우선, 최종 누적 난이도 차이는 추후 검증.

| Area 수 | Diffuse | Separated | Concentrated | Mixed |
|---|---:|---:|---:|---:|
| 1–2 | 100 | 0 | 0 | 0 |
| 3–5 | 40 | 60 | 0 | 0 |
| 6–9 | 15 | 40 | 45 | 0 |
| 10–14 | 5 | 25 | 50 | 20 |
| 15+ | 5 | 15 | 35 | 45 |

기본 확률 가중치에 caller 배수(Hard 예: Diffuse .4, Separated/Mixed 1.5)와 Route 적합도 적용. 긴 경로(비허브 Area≥4) 또는 두 개 이상 긴 루트(≥2)면 Separated×1.5, 아니면 .75. 소속 3개 이상 공유 중심 및 N≥6이면 Concentrated×1.75, 아니면 hub 존재 시 1.25. Mixed는 허브≥2와 긴 루트≥2이면 ×1.75, 아니면 hub 존재 시 1.15, 없으면 .75. 비인접 Area 쌍이 없으면 Separated/Mixed 가중치 0. 정규화 후 seed 선택; 전체 가중치 0이면 Diffuse. N=0도 Diffuse.

### 4.2 역할 지정 (V13.8)

| Layout | 목표 중심 수(실제 Area로 clamp) | 목표 완충 비율 |
|---|---:|---:|
| Diffuse | 0 | 0 |
| Concentrated | 1 | .6 |
| Separated | max(2, round(.3N)) | .3 |
| Mixed | max(2, round(.2N)) | .4 |
| Specialized | forced+floor(N/8) | .5 |

0 전투 정책은 일반 중심 목표 0, 명시 강제 Special 유지. 후보는 Area만, 강제 Special 우선. 중심끼리 직접 인접 금지. 배치 후보 최대 SelectionVariants(기본4, 최대8), 단일 중심 1회. 최소 충돌 후보와 거리/루트 다양성 대안 생성; 최대 실제 중심 수 → 공유 주 중심(분리형 제외) → 활용 루트 수 → 최소 간격 순 비교. seed로 동점 처리. P3 선형 양 끝 선택 검증. 일반 그래프의 최대 독립집합 최적해는 보장하지 않음. 목표 미달 허용, 강제 인접 등 계약 위반은 실패.

완충 목표=min(N-K,max(K,ceil(N*ratio))) (K>0 및 PreferRest). 직접 인접 중심 커버(공유 가능) 우선, 루트 각 방향 첫 일반 Area, 이후 루트 거리/그래프 거리/seed로 채운다. RequireRest=true라면 직접 Rest 미확보 실패, 현재 실험에서는 false. Terminal은 역할 Terminal, Normal은 남은 Area. 완충 기능과 Rest 역할은 구분한다.

## 5. 난이도 수학 모델 및 분배 계약 (V13.8)

기호: N=Area 수, k=CombatPerArea, N0=ReferenceAreaCount, alpha=CombatExponent, Cref/Mref=정규화 기준, T=복합 상한. 모든 노드 ID에 대응하는 배열; 공유 노드 한 번만 계산.

RouteDistances: 순서 있는 각 루트를 양방향 스캔, Cycle은 wraparound, 공유 노드에서 최소 거리, 중심 없는 루트는 다중 시작 BFS 그래프 거리 fallback. 거리 단위는 간선 수. d=중심까지 거리, t=min(1,d/TransitionDistance) (중심 없음이면 1). Normal(비 Diffuse)의 전투 가중치에 .75+.25t, 모든 Normal 이동량에 .8+.2t 적용(기본값).

| 역할/구성 | 목표 전투 강도 w | CombatMaxFactor | 이동 factor |
|---|---:|---:|---:|
| Diffuse Normal | .9 | 1.5 | 1 |
| 일반 Normal | .6 | 1.5 | 1 |
| Concentrated Normal | .25 | 1.5 | 1 |
| Rest | .08 | .3 | .1 |
| Combat(분리 등) | 3.2 | 4 | .2 |
| Concentrated Combat | 4 | 4 | .2 |
| Mixed primary/secondary | 4 / 2.2 | 4 | .2 |
| Special | 5 | 8 | .5 |

이동 총량 Bm=MovementPerArea*N0*(N/N0)^MovementExponent. Area당 기준 Bm/N에 역할 factor 및 거리 보정 적용. 실제 이동 합은 Bm 이하. 개별 상한은 min(Mref,T*Mref,역할 상한), 전투/완충/특수의 기존 M 상한 적용. 이동 목표가 불가능하면 명시 실패; 무한 복구하지 않는다.

W=sum(w), scale=k*(W/N0)^(alpha-1), W=0 또는 k=0이면 scale=0. 각 Area의 요청 C_i=scale*w_i, 방 요청량 R=sum(C_i). (alpha=1에서는 중심의 목표 강도는 방의 길이와 무관.)

각 Area의 상한 U_i는 min(Cref, Cref*max(0,T-M_i/Mref), 1.15*C_i, scale*CombatMaxFactor(role)); Rest는 추가로 RestCombatLimit. Terminal=0. Special은 명시 exception의 T 및 이동 상한 사용(전투 Cref 상한 유지).
- Mixed 보조 중심 상한≤.75*min(주 중심 요청, 주 중심 상한).
- 비중심 상한≤.5*min(모든 중심의 min(요청, 상한)).
- 이는 하드 상한. 양의 가중치/상한 내에서 방 전체 실현 가능 예산 B=min(R,sum(U_i)). U=R-B를 UnassignedCombat으로 기록(수요가 실현되지 않은 양). 기존 water-filling으로 max 1회 분배; 0이면 0회. 별도 루트 예산 장부/강제 overflow 금지. 일반 영역이 목표보다 약간 높아질 수는 있으나 envelope를 넘지 않는다.
- 성공: 모든 예산 비음수, 개별 cap 및 정규화 C/Cref+M/Mref≤T, sum(C)=B, sum(M)≤Bm. Start에서 finalCombat+removedCombat=B. Role이 Combat라도 최종 C=0이면 적 생성 금지. RequestedCombat=TotalCombat+UnassignedCombat. 이동 allowance=AllocatedMovementBudget+UnusedMovementBudget.
- 결과: Status, Layout, Roles, Budgets(NodeId,C,M), Target/ActualCenters, PrimaryCenterId, Target/ActualRest, SelectionCandidates, Attempts/Trace, RequestedCombat/TotalCombat/UnassignedCombat, RouteCombatScale, RouteCombatTargets/Caps/MovementTargets, DistanceToCenter/RouteDistanceToCenter, 시간 및 회계. 실패 시 유효하지 않은 부분 역할/예산 배열 반환 금지.

### 5.1 현재 진단 정책 (생산 기본값 확정 아님)

| fixture | CombatPerArea | MovementPerArea | Main/Radial/Branch/Connector/Cycle |
|---|---:|---:|---|
| Start/Common | 10 | 8 | 2 / 2 / 2 / 2 / 2 |
| Hard | 16 | 10 | 2.8 / 2.6 / 2.6 / 3 / 2.8 |
| Elite | 24 | 12 | 2 / 2.4 / 2.4 / 2 / 2 |
| Reward | 2 | 6 | 1 / 1 / 1 / 1 / 1 |

N0=10, alpha=MovementExponent=1, MaxAreas=24, ChordProduct=12, Cref=Mref=100, T=1, normal center M cap=5, Rest C/M cap=5, Elite Special T=1.5, M cap=50. Envelope=1.15, BackgroundToCenter=.5, SecondaryToPrimary=.75, TransitionDistance=3, NearCombatFactor=.75, NearMovementFactor=.8, SelectionVariants=4. 역할별 가중치와 상한은 조정 가능. 이전 CenterWeight/StructuralWeight와 legacy MaxAttempts 등은 호환 계획기에서 사용.

## 6. 실측 검증 (사용자 Unity Editor CSV 재집계)

2026-12-17 사용자가 제출한 최신 CSV(13개, V13.6 room-composition, V13.7 route-composition, V13.8 route-gameplay)를 재집계하였다. V13.6은 extra 0/2/5/12 × seeds 0..15, V13.7/8은 seeds 0..63, 각 지원 topology/doors 0..6 × 5 fixtures. 각 8,960건. V13.6은 샘플 정의가 다르므로 직접 paired 비교는 V13.7/8만 한다. 아래 타이밍은 해당 재실행 CSV의 평균/선형 보간 P95/최대이며 Unity Editor 환경 의존. Play Mode 물리 생성 성능이 아니다.

| 지표 | V13.6 | V13.7 | V13.8 |
|---|---:|---:|---:|
| 성공 | 8960 | 8960 | 8960 |
| 중심 생략 | 33 | 42 | 0 |
| 게임성 시도 0 / 1회 | 48 / 8912 | 23 / 8937 | 23 / 8937 |
| 평균 totalMs | .037353 | .060898 | .073479 |
| P95 totalMs | .057305 | .098605 | .150415 |
| 최대 totalMs | 9.866 | 10.8023 | 9.1483 |

V13.7/8: case 구조/레이아웃 열, routes 전체, nodes 구조 열 동일 확인. 24,640 routes, 37,120 segments, 116,118 nodes, 복수 루트 노드 8,320, 엄격한 논리 지름길 1,280/1,280. V13.8에서 기존보다 중심 개수 증가 42건, 감소 0건, 모든 목표 완충 확보(목표/실제 각 33,915). SelectionCandidates: 0회 2,462건, 1회 2,427건, 4회 4,071건. 분배 0회 23건/1회 8,937건. 중심 배치 후보 탐색과 allocation 시도를 혼동하지 않는다. RouteDistance와 graph distance가 다른 노드 1,298.

| fixture | V13.7 평균 전투 총량 | V13.8 평균 요청 | V13.8 평균 실현 |
|---|---:|---:|---:|
| Common | 89.4141 | 74.4465 | 74.4465 |
| Hard | 189.5179 | 152.8772 | 152.8772 |
| Elite | 232.4196 | 230.0046 | 224.1053 |
| Reward | 10.7723 | 9.6951 | 9.6951 |
| Start(제거 전) | 89.4141 | 74.4465 | 74.4465 |

집중형 평균 주 중심 점유율: Common 42.1145%→76.4035%, Hard 36.0919%→71.2766%. 중심 실제 C는 Common 645건 모두 40, Hard 590건 모두 64. Elite Special 1,792개 모두 100; 요청 120 중 일부를 허용 범위 안에서 다른 영역에 분배하고, 남은 미할당은 1,125건(모두 Elite), 합계 10,571.652, Elite 방 평균 5.899359(최대20). 요청·실현·미할당 회계 최대 절대 오차 5.7e-14, 이동 회계 4.3e-14, 전투 final+removed 오차 0, profile combat cap 위반 0. 전투/완충/복합 상한 등 Editor 검증과 회귀 테스트를 통과했으나 모든 가능한 그래프를 증명한 것은 아니다.

### 6.1 완충 해석과 마감 결정

직접 Rest 인접: V13.7 12,544/13,151, V13.8 11,897/13,193. 하지만 Rest 또는 Terminal 직접 인접 기준으로는 각각 13,151/13,151 및 13,193/13,193이다(노드 간선 CSV 재집계). Terminal은 예산 0이며 일반 영역도 낮은 강도/무적 구간일 수 있다. 따라서 명시적 Rest 인접률 하락을 실패로 단정하지 않으며 전투 중심 위치를 다시 강제로 변경하지 않는다. Terminal이 실제로 충분한 휴식 공간인지는 물리 연결, 적의 접근, 플레이 체류 시간에 달려 있다. 향후 기능적 완충은 적 존재/이동 난이도/시간/공간 분리로 평가한다.

### 6.2 재현 절차 및 산출물

Unity 메뉴 PatchNote > Diagnostics:
- Run v13 gameplay budget checks (V13.2)
- Run v13 gameplay plan batch (legacy)
- Run v13 room composition batch (V13.6)
- Run v13 route composition batch (V13.7)
- Run v13 route gameplay batch (V13.8; 내부에서 동일 그래프 V13.7 비교)

Library/PatchNote/ CSV 이름: v13-gameplay-plan-{cases,attempts,nodes}, v13-room-composition-{cases,attempts,nodes}, v13-route-composition-{cases,routes,nodes,attempts}, v13-route-gameplay-{cases,routes,nodes,attempts,comparison,profiles}. 복합 키는 fixture/topology/doors/seed(legacy에는 areas 또는 baseExtra 추가), 노드는 nodeId, 루트는 routeId/segment. V13.8 cases는 최종 전투 제거 전 TotalCombat, finalCombat/removedCombat 분리. profiles의 target/cap은 제거 전, 실제 combat은 제거 후. comparison의 Start primary share=0. CSV 원본은 로컬 진단 산출물이며 저장소에 대용량 파일을 추가하지 않았다. 실제 사용자의 최근 업로드를 기준으로 한 요약이며 독립 Unity 재실행은 하지 않았다.

## 7. 결정 보류 / 알려진 한계

- 논리 단계 동결: 그래프 구조 및 게임성 계획의 현재 계약을 기준선으로 삼는다. 후속 물리 실현에서 실제 계약 불일치가 발견된 경우에만 필요한 변경을 명시한다.
- 기존 RoomMaker 물리 preview/인게임 경로는 schema 1 기반, 새 GrowthRootId·Route schema 2를 실제 물리 생성기에 연결하지 않았다. entry=첫 생장이라는 옛 가정과 물리적 방향/포트 계약은 영역 통합 시 검토.
- Chord의 논리 단축은 물리적 거리/생성 가능성의 보장이 아니다. 루트 길이의 전역 상한/경로 길이 정책의 밸런스 검증은 물리 단계에서 수행.
- 역할 비율, 가중치, reference 값은 진단용. Elite의 높은 평균 총량과 Special saturation은 의도한 국소/누적 난이도 차이를 플레이에서 확인한 뒤 조정. 미할당을 무조건 실패로 보지 않는다.
- 적 배치는 절대 비용 소진이 아니라 상대적 목표 난이도로 변경할 예정. 예: q=C_i/Cref, 하위 실현기는 q와 물리 전투 공간, 적 특성, 예상 교전 시간 등으로 구성. 방별 최대값으로 정규화하면 방 난이도 차이를 지울 수 있으므로 공통 진행 단계 기준 사용 검토. 아직 구현되지 않았으며 100이 최대 상대 강도라는 해석도 향후 정책.
- 적 배치/공간 점유량/실제 휴식/Play Mode/전체 방 생성 성공률은 미검증. 예산 분배의 수학적 성공을 체감 난이도 성공으로 간주하지 않는다.
- V13.8 기본 후보 탐색은 유한 휴리스틱; 강제 Special, 큰 규모, 극단 정책에서 결과를 보장하지 않음. 이동 목표 위반 시 명시 실패, 복구 추가 보류.
- 기존 V13.1 물리 region-first 개선 및 V12 terrain budgets(MainBudget/FieldBudget)은 별도 기능으로 유지. 게임성 C/M을 지형 수량으로 직접 치환 금지.

## 8. 다음 대화 인계 — V13.9 영역 설계

> 아래는 V13.8 당시의 인계 기록이다. 후속 구현과 검증 결과는 [V13.9 지형 생성](V13_9_TERRAIN.md)에서 확인한다.

**시작점: 그래프를 더 최적화하지 말고 Area의 정의 및 공간 요구/입출력 계약을 먼저 설계한다.** V13.8 논리 그래프와 게임성 계획이 제공하는 계약을 기준으로 진행. 코드 구현은 설계 합의 후. 다른 독립 함수의 계약 충족을 가정하고, 계약 변경은 별도 표시한다.

입력 후보(이미 존재하는 정보): NodeId/Seed/Type/Degree, 인접 edge, RouteIds와 각 루트 순서/종류, IsHub/IsIntersection, EntryId/GrowthRootId/Growth, Roles, 최종 C/M, 방 정책 및 별도의 플레이어 기본 이동 프로필. Area 하나가 게임성 소유 단위라는 원칙 유지. Terminal은 독립 예산 0이지만 문/접속 공간 요구가 있을 수 있다.

아래는 **후속 설계 순서 제안이며 아직 확정된 구현 계약이 아니다.**
1. Area의 정의와 책임: 영역 경계, 소유권, 공간 요구량, 연결부, 내부 활동 공간. 좌표계(지역 좌표/방 좌표 변환), 길이/면적 단위, 결과/실패 상태 정의.
2. 게임성 강도 및 구조 차수/루트 관계에 따른 공간 요구 산정. C/M은 강도 목표, 지형 수량/실제 면적과 별도. 밀도/형태/공간 요구에 대한 정책과 예외.
3. 내부 구조 유형, 루트 교차 및 주/보조 지형 관계. 공유 중심 하나의 영역, 복수 연결 요구를 함께 만족.
4. 연결 포트 계약: edge마다 대응, 접근 방향, 포트의 지역 좌표/공간, 필요한 여유, 필수 양방향 연결. 아직 실제 연결 가능성 보장 전.
5. 영역 내부 경로 및 독립 지형 생성과 연동. 개별 지형(기본 이동/점프, 충돌/보호 공간) 검증, 영역 내부 포트 간 연결/게임성 평가.
6. 영역 단위 생성 및 독립 테스트. 그 이후 방 단위 생장/배치/충돌/루트 연결, 실제 물리 검증.
7. 상대적 적 배치와 실제 난이도 및 기능적 완충 평가. 시작 방 무전투, 보스 사전 제작/다음 스테이지, 기본 능력으로 필수 경로 접근 유지.

다음 작업에서는 사용자와 1번의 정의, 입력과 출력, 단위, 소유권, 제약을 우선 합의하고 나머지 단계의 구체적인 구현을 임의로 확정하지 않는다. 진행 중 다른 알고리즘 계약의 수정이 필요하면 명확히 분리한다.

## 9. 저장소 운영

V13.6–8은 동일 v13/6-room-composition 브랜치에서 진행했다. 사용자 요청에 따라 그래프 설계 단계 마감 시 한 번 master에 통합하고, 다음 영역 설계는 별도의 작업 단위에서 시작한다. 과거 브랜치 전체 정리는 이번 요청 범위가 아니다. master 통합은 논리 단계 승인이지 물리/게임 전체 완료가 아니다.
