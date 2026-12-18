# Consumer updates implementation plan

**Goal** — 배포 태그를 검증하고 도구와 Unity 변경을 독립된 PR로 제공한다.

## 검증 순서

- [ ] common/tools에서 버전 비교, 해시 검증, Unity 버전 역행 방지와 고정 URL 제외 테스트를 작성하고 실패를 확인한다.
- [ ] 배포 워크플로와 업데이트 스크립트를 구현하고 python -m unittest discover common/tools 로 확인한다.
- [ ] 템플릿과 기존 게임에 고정된 스크립트를 연결하고 별도 읽기 전용 CI와 병합 조건을 검증한다.
- [ ] 각 기본 브랜치에서 수동 실행해 변경이 없을 때 PR이 생기지 않는지 확인한다.
