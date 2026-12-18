# bun3-kit

게임 서버/클라 공용 모듈 모노레포. `Bun3.*` NuGet 패키지(GitHub Packages, `nuget.pkg.github.com/Bun3`)와
얇은 템플릿(bun3-server-template)으로 구성되며, 각 게임 프로젝트는 이 패키지들을 조립해서 만든다.

## 최상위 설계 방침 — 프레임워크가 최대한 지원한다

**이 레포의 제1 원칙: 재사용 가능한 것은 전부 프레임워크(패키지) 단에서 지원하고,
게임 레포에는 그 게임의 도메인 코드만 남긴다.**

- 소유자는 솔로 개발자이고 이 패키지들을 여러 게임에 반복 사용한다. "게임이 직접
  짜게 둘까, 프레임워크가 지원할까?"의 기본 답은 **프레임워크가 지원한다**이다.
  (예: Player 틱/주기 저장의 동시성 처리를 게임 책임으로 미루는 설계는 기각 대상)
- 판단 기준: 두 번째 게임에서도 똑같이 짜게 될 코드라면 프레임워크 몫이다.
  게임마다 달라지는 것(스키마, 밸런스, DB 매핑, 콘텐츠 로직)만 게임 몫이다.
- 템플릿/게임 레포에 공용 로직이 쌓이기 시작하면 즉시 이 레포의 패키지로 내린다.
- 단, 프레임워크는 도메인을 모른다 — 게임 지식이 필요한 지점은 훅/델리게이트로
  연다(로더, 저장, 검증기 델리게이트 확장점 등 기존 패턴 참고).

## 작업 관례

- Follow [the repository .editorconfig](.editorconfig) for C# in common, server, Unity packages and tests.
  Use four spaces and Allman braces, including empty blocks, properties and block lambdas.
  Array initializers may stay inline when the entire line fits in 120 columns.
  Use _camelCase for private instance fields and PascalCase for constants and public methods.
  Preserve names used by serialization or reflection.
  Maintain setup, hook templates and validation in [Bun3.RepositoryTools](common/src/Bun3.RepositoryTools/README.md).
  The kit imports these sources directly. Consumer projects pin the source package and keep their own pathspecs.
  Run `dotnet run --project .github/style` at the repository root to check braces and long expressions.
  The same check runs on pull requests and pushes to main.
  The local pre-commit hook checks staged C# files only. Run `dotnet run --project .github/style -- --staged`
  to reproduce it. On Windows, run `setup.bat` after cloning to install the Git hook, Git LFS hooks and
  shared plugins for installed Codex and Claude Code CLIs. Use `setup.bat -HooksOnly` to skip AI setup.
  Requires Git with Git LFS and the .NET 10 SDK. Codex adds plugins to the user profile, Claude uses project scope.
  Keep braces even for single-statement conditions and loops. Put one statement per line
  and wrap long expressions and argument lists around 120 columns. Preserve public API
  and Unity serialized names. Exclude vendor and generated sources from bulk formatting.
  See [Microsoft C# conventions](https://learn.microsoft.com/dotnet/csharp/fundamentals/coding-style/coding-conventions)
  and [Unity formatting guidelines](https://unity.com/how-to/formatting-best-practices-c-scripting-unity).

- 레포 최상위 분기는 `common/` `server/` `unity/` 셋뿐이다 — 신규 패키지는 반드시
  이 세 영역 하위(`<영역>/src/<패키지>`, `<영역>/tests/<테스트>`)에 둔다.
  공용(클라+서버) 패키지는 common, 서버 전용은 server, Unity 전용은 unity.

- 설계·구현 흐름: superpowers 브레인스토밍 → 스펙(`docs/superpowers/specs/`) →
  플랜(`docs/superpowers/plans/`) → SDD 실행. 스펙이 결정의 원본이다.
- 패키지 코드: netstandard2.1 + C#9(블록 네임스페이스), 모든 public 멤버 영어
  XML 문서, 빌드 경고 0, 라이브러리 await에는 `ConfigureAwait(false)`.
- 주석·문서 언어 규칙 (`docs/` 제외 전부 — 코드, README, 패키지 메타데이터 등):
  - **영어만 쓴다** — 코드 파일에 한글 금지(주석·XML 문서·문자열 리터럴의 개발자용
    텍스트 포함). 한국어 설명이 필요한 내용은 `docs/`의 md가 정본이다.
  - 예외: 에디터 UI 번역 파일(`*.po`)의 번역문(`msgstr`)은 그 언어로 쓴다. 원문(`msgid`)은
    코드의 영어 문장 그대로다.
  - **레거시(idlez, growninja) 언급 금지, 타 패키지 참고 언급 금지** — 출처·근거·
    설계 배경은 전부 `docs/`(스펙·플랜·research)에만 적는다.
  - **최소화된 필요한 주석만** — 코드가 못 보여주는 제약·계약만 주석으로 남기고,
    구현 경위·정당화·다음 줄 설명 주석은 쓰지 않는다.
- 코드 구성 — **.NET 기조**(폴더=네임스페이스 + BCL 파일 실태,
  근거: `docs/research/2026-08-19-folder-organization-methodologies.md`):
  - **폴더 = 네임스페이스**(IDE0130·Unity 공식 권고). 하위 폴더는 서브네임스페이스를
    만들 때만 두고, 단일 네임스페이스 폴더는 파일이 많아도 평평하게 유지한다
    (BCL `System/` 실태). 타입 종류별 폴더(enum/interface 모음)는 만들지 않는다 —
    응집된 API의 네임스페이스를 폴더 때문에 쪼개지도 않는다.
  - **동명 제네릭·밀접한 형제 타입은 같은 파일**(BCL: `Tuple.cs`, `Action.cs` —
    예: `Popup.cs`에 `Popup` + `Popup<TResult>`). 제네릭이 단독 파일을 가질 수밖에
    없을 때만 파일명은 `타입{T}.cs`(SA1649 stylecop 컨벤션 — 백틱 `` 타입`1.cs `` 금지).
  - **partial = `타입.역할.cs`**(BCL: `MemoryExtensions.Trim.cs` — 예:
    `PopupStack.Push.cs`, `Util.Component.cs`). 각 파일 머리에 담당 역할 주석 한 줄,
    본체 XML 문서에 partial 구성을 적는다.
- 네트워크 라이브러리 어댑터 패키지는 라이브러리 고유 접미사로 짓는다 — Netcode for
  GameObjects는 `.ngo`(예: `com.bun3.unity.rooms.ngo`). `com.unity.netcode`가 Netcode
  for Entities의 패키지 ID라서 `.netcode`는 대상을 구분하지 못한다.
- 네이밍: `using`으로 감싸는 수명 타입은 `~Scope` 접미
  (예: `CancellationScope`, `ButtonInteractableScope`, `PopupCloseScope`).
- 범용 헬퍼는 패키지 로컬 클래스가 아니라 아래 계층의 Util로 내린다 — Unity 범용은
  `Bun3.Unity.Core.Utils.Util` partial 확장 메서드(`Util.<주제>.cs`, 예: `SafeDestroy`),
  클라+서버 범용은 `Bun3.Common`.
- **런타임 문자열 할당 최소화**: 프레임워크 코어는 핫패스에서 문자열을 만들지 않는다 —
  포맷은 `TryFormat(Span<char>)` 패턴, 식별자는 기동 시 1회 인터닝, 로그는 저빈도 경로만.
  Unity 계층은 ZString + TMP `SetText` 적극 사용(목표: Unity에서 `.text` 문자열 할당 제로).
  틱/패킷 핫패스 무할당 규율(클로저·LINQ·스냅샷 복사 금지)은 전 패키지 공통.
- 퍼블리시: 내용이 바뀌면 반드시 버전을 올린다 — **같은 버전 재퍼블리시 금지**.
- 커밋: `writing-gitmoji-commits` 스킬을 따른다(커밋 경계·후보 검증·메시지 양식).
  여러 문단 메시지는 `git commit -m "<제목>" -m "<본문>"`처럼 문단마다 `-m`으로 넘긴다
  (here-string을 bash로 돌리면 메시지가 깨진다).
