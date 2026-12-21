# V14 발판 단독 검사

Unity Edit Mode에서 PatchNote → Diagnostics → V14 island preview를 연다.
Stage seed를 설정하고 Preview one island per room을 누르면 새 빈 씬을 추가하고 방마다 한 줄씩 생성한다.
Hierarchy에서 방을 선택하고 F로 이동한다. 테스트 씬은 저장할 필요가 없다.
기존 RoomMaker와 플레이 씬에는 연결하지 않는다. 기본 MapTree로 예산과 슬롯을 산출한다.
시작 및 보스는 슬롯이 없어 건너뛴다. 일반 방 중심의 프로토타입으로 하드는 일반 지형을 공유하며
엘리트 전용 투기장과 요새는 후속 작업이다. 저장소는 CampSupply 대역이다.

건축물 및 정예 배정 후 모든 슬롯 중 하나를 균등 추출하므로 건축물이 없는 표본도 정상이다.
CampMain에는 휴식 및 순찰 인원의 초기 위치만 표시한다. 일반 적도 정지 상태이며 정예와 Ranged는
Chaser의 그림과 충돌체를 사용한 별도 무동작 프리팹이다. 상층은 3~4칸에 한 명만 배치한다.
가격 배열 순서는 Hybrid, Healer, Barrier, Summoner, Commander다. 설정 및 가중치는 가안이다.
gravity는 양의 중력 가속도이며 미리보기에서 플레이어 수치를 자동으로 읽지 않는다.

Check 64 stages는 씬을 만들지 않고 예산, 슬롯 수, 선택 표본의 재현성, 지형점 순서, 표면,
단차와 복층 접근 조건을 검사한다. 평탄한 하층에서 정점에 두 번째 점프를 쓰는 근사 검사다.
Unity 실제 물리, 전체 장애물 궤적 및 전투 동작은 별도로 검증해야 한다.
