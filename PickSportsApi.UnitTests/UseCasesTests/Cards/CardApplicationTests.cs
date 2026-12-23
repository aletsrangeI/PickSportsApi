using Domain.Cards;
using Domain.Entities;
using Domain.Enums;
using FluentAssertions;
using Interface.Persistence;
using Moq;
using UseCases.Cards;

namespace PickSportsApi.UnitTests.UseCasesTests.Cards;

public class CardApplicationTests
{
    private const int QuinielaId = 7;
    private const int UserId = 100;
    private const int MemberId = 1;
    private const int OtherMemberId = 2;
    private const int LeagueId = 3;
    private const int SeasonId = 9;
    private static readonly DateTime T0 = new(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly Mock<IUnitOfWork> _uow = new();
    private readonly Mock<IQuinielaRepository> _quinielas = new();
    private readonly Mock<IQuinielaMemberRepository> _memberRepo = new();
    private readonly Mock<ILeagueRepository> _leagues = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<ICardRepository> _cards = new();
    private readonly Mock<ICardUseRepository> _cardUses = new();

    private readonly List<QuinielaMember> _roster = new();
    private readonly List<CardUse> _uses = new();
    private IReadOnlyList<int> _mvpWeeks = Array.Empty<int>();
    private readonly List<CardPack> _packs = new();
    private readonly List<MemberCard> _copies = new();
    private readonly List<CardImageInfo> _imageInfos = new();
    private IReadOnlyList<int> _weeksEarning = Array.Empty<int>();
    private Func<int, int> _rng = _ => 0;

    public CardApplicationTests()
    {
        _uow.SetupGet(u => u.Quinielas).Returns(_quinielas.Object);
        _uow.SetupGet(u => u.QuinielaMembers).Returns(_memberRepo.Object);
        _uow.SetupGet(u => u.Leagues).Returns(_leagues.Object);
        _uow.SetupGet(u => u.Users).Returns(_users.Object);
        _uow.SetupGet(u => u.Cards).Returns(_cards.Object);
        _uow.SetupGet(u => u.CardUses).Returns(_cardUses.Object);

        _users.Setup(u => u.GetAsync(It.IsAny<int>())).ReturnsAsync(new User { Role = "USER", Active = true });
        _quinielas.Setup(q => q.UpdateAsync(It.IsAny<Quiniela>())).ReturnsAsync(true);
        _memberRepo.Setup(m => m.GetMembersAsync(QuinielaId)).ReturnsAsync(() => _roster.ToList());

        _cards.Setup(c => c.GetMemberPacksAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int quinielaId, int memberId, CancellationToken _) => _packs.Where(p => p.MemberId == memberId).ToList());
        _cards.Setup(c => c.GetQuinielaCardsAsync(QuinielaId, It.IsAny<CancellationToken>())).ReturnsAsync(() => _copies);
        _cards.Setup(c => c.GetImageInfosAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => _imageInfos);
        _cards.Setup(c => c.GetWeekIdsEarningPackAsync(QuinielaId, It.IsAny<int>(), SeasonId, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _weeksEarning);
        _cards.Setup(c => c.TryAddPackAsync(It.IsAny<CardPack>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _cards.Setup(c => c.GetWeekIdsEarningMvpPackAsync(QuinielaId, It.IsAny<int>(), SeasonId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _mvpWeeks);
        _cardUses.Setup(c => c.GetMemberUsesAsync(QuinielaId, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _uses.ToList());
    }

    private CardApplication CreateApp() =>
        new(_uow.Object, new CardPackEngine(), new ScriptedCardRandom(m => _rng(m)));

    private Quiniela SetupQuiniela(
        bool cardsEnabled = true,
        string leagueCode = CardCatalog.LeagueCode,
        bool archived = false,
        QuinielaType type = QuinielaType.Sports,
        int? seasonId = SeasonId)
    {
        var quiniela = new Quiniela
        {
            Id = QuinielaId,
            Name = "Liga MX",
            QuinielaType = type,
            LeagueId = LeagueId,
            SeasonId = seasonId,
            OwnerId = 1,
            IsActive = !archived,
            ArchivedAt = archived ? T0 : null,
            CardsEnabled = cardsEnabled,
            Active = true
        };
        _quinielas.Setup(q => q.GetAsync(QuinielaId)).ReturnsAsync(quiniela);
        _leagues.Setup(l => l.GetAsync(LeagueId))
            .ReturnsAsync(new League { Id = LeagueId, Code = leagueCode, WeeksCount = 17, Active = true });
        return quiniela;
    }

    private QuinielaMember AddMember(int id, string alias, string role = "MEMBER", bool active = true, string? avatarUrl = null)
    {
        var member = new QuinielaMember
        {
            Id = id,
            QuinielaId = QuinielaId,
            UserId = UserId + id,
            Alias = alias,
            Role = role,
            Active = active,
            User = new User { Id = UserId + id, AvatarUrl = avatarUrl, Role = "USER", Active = true }
        };
        _roster.Add(member);
        return member;
    }

    /// <summary>Miembro que llama (UserId) con su membresía.</summary>
    private QuinielaMember SetMembership(string role = "MEMBER")
    {
        var me = AddMember(MemberId, "Ana", role);
        me.UserId = UserId;
        _memberRepo.Setup(m => m.GetMembershipAsync(QuinielaId, UserId)).ReturnsAsync(me);
        return me;
    }

    private void SetUserRole(string role) =>
        _users.Setup(u => u.GetAsync(UserId)).ReturnsAsync(new User { Id = UserId, Role = role, Active = true });

    private CardPack AddPack(int id, int weekNumber, int memberId = MemberId, DateTime? openedAt = null, params int[] numbers)
    {
        var pack = new CardPack
        {
            Id = id,
            QuinielaId = QuinielaId,
            MemberId = memberId,
            WeekId = weekNumber,
            SetCode = CardCatalog.SetCode,
            OpenedAt = openedAt,
            Week = new Week { Id = weekNumber, WeekNumber = weekNumber, SeasonId = SeasonId, Name = string.Empty },
            Active = true
        };
        pack.Cards = numbers
            .Select((n, i) => new MemberCard
            {
                CardPackId = id, Slot = i + 1, CardNumber = n, QuinielaId = QuinielaId,
                MemberId = memberId, IsNew = true, Active = true
            })
            .ToList();
        _packs.Add(pack);
        return pack;
    }

    private void AddCopy(int memberId, int cardNumber) =>
        _copies.Add(new MemberCard { MemberId = memberId, CardNumber = cardNumber, QuinielaId = QuinielaId, Active = true });

    private void VerifyNoPacksCreated() =>
        _cards.Verify(c => c.TryAddPackAsync(It.IsAny<CardPack>(), It.IsAny<CancellationToken>()), Times.Never);

    // ---------------- Álbum ----------------

    [Fact]
    public async Task Album_NotMember_Fails()
    {
        SetupQuiniela();

        var result = await CreateApp().GetAlbumAsync(QuinielaId, UserId);

        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("No eres miembro de esta quiniela.");
    }

    [Fact]
    public async Task Album_QuinielaMissing_Fails()
    {
        var result = await CreateApp().GetAlbumAsync(QuinielaId, UserId);

        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("La quiniela no existe.");
    }

    [Fact]
    public async Task Album_CardsDisabled_ReturnsEmptyAlbumAndCreatesNoPacks()
    {
        // Arrange
        SetupQuiniela(cardsEnabled: false);
        SetMembership();
        _weeksEarning = new[] { 1, 2 };

        // Act
        var result = await CreateApp().GetAlbumAsync(QuinielaId, UserId);

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Data.IsEligible.Should().BeTrue();
        result.Data.CardsEnabled.Should().BeFalse();
        result.Data.Packs.Should().BeEmpty();
        result.Data.Cards.Should().BeEmpty();
        result.Data.Collectors.Should().BeEmpty();
        VerifyNoPacksCreated();
        _cards.Verify(c => c.GetWeekIdsEarningPackAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public async Task Album_NotEligible_ReturnsEmptyAlbumAndCreatesNoPacks(bool leagueOk, bool hasSeason, bool sports)
    {
        // Arrange: falla una sola de las tres condiciones (liga, temporada o tipo de quiniela).
        SetupQuiniela(
            leagueCode: leagueOk ? CardCatalog.LeagueCode : "mex.2",
            seasonId: hasSeason ? SeasonId : null,
            type: sports ? QuinielaType.Sports : QuinielaType.CustomEvents);
        SetMembership();
        _weeksEarning = new[] { 1 };

        // Act
        var result = await CreateApp().GetAlbumAsync(QuinielaId, UserId);

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Data.IsEligible.Should().BeFalse();
        result.Data.CardsEnabled.Should().BeFalse();
        result.Data.Cards.Should().BeEmpty();
        VerifyNoPacksCreated();
    }

    [Fact]
    public async Task Album_Enabled_CreatesOnePackPerEarnedWeek()
    {
        // Arrange
        SetupQuiniela();
        SetMembership();
        _weeksEarning = new[] { 1, 2 };

        // Act
        var result = await CreateApp().GetAlbumAsync(QuinielaId, UserId);

        // Assert
        result.Data.CardsEnabled.Should().BeTrue();
        _cards.Verify(c => c.GetWeekIdsEarningPackAsync(QuinielaId, MemberId, SeasonId, 17, It.IsAny<CancellationToken>()), Times.Once);
        foreach (var weekId in new[] { 1, 2 })
        {
            _cards.Verify(c => c.TryAddPackAsync(It.Is<CardPack>(p =>
                p.WeekId == weekId && p.MemberId == MemberId && p.QuinielaId == QuinielaId
                && p.SetCode == "LMX1" && p.Active), It.IsAny<CancellationToken>()), Times.Once);
        }
    }

    [Fact]
    public async Task Album_Archived_CreatesNoPacksButStillShowsExistingOnes()
    {
        // Arrange
        SetupQuiniela(archived: true);
        SetMembership();
        AddPack(1, 4, openedAt: T0);
        _weeksEarning = new[] { 5 };

        // Act
        var result = await CreateApp().GetAlbumAsync(QuinielaId, UserId);

        // Assert
        result.Data.CardsEnabled.Should().BeTrue();
        result.Data.Packs.Should().ContainSingle(p => p.Id == 1);
        VerifyNoPacksCreated();
    }

    [Fact]
    public async Task Album_CountsBaseAndRareNumbersAndCopies()
    {
        // Arrange: copias 1 (x2), 5, 61 y 70 del miembro; una copia ajena que no debe contar.
        SetupQuiniela();
        SetMembership();
        AddCopy(MemberId, 1);
        AddCopy(MemberId, 1);
        AddCopy(MemberId, 5);
        AddCopy(MemberId, 61);
        AddCopy(MemberId, 70);
        AddCopy(OtherMemberId, 2);

        // Act
        var result = await CreateApp().GetAlbumAsync(QuinielaId, UserId);

        // Assert
        result.Data.BaseOwned.Should().Be(2);
        result.Data.RareOwned.Should().Be(2);
        result.Data.BaseTotal.Should().Be(60);
        result.Data.RareTotal.Should().Be(31);
        result.Data.SetCode.Should().Be("LMX1");
        result.Data.Cards.Should().HaveCount(91);
        result.Data.Cards.Single(c => c.Number == 1).Copies.Should().Be(2);
        result.Data.Cards.Single(c => c.Number == 2).Copies.Should().Be(0);
    }

    [Fact]
    public async Task Album_PacksListUnopenedFirstThenNewestWeek()
    {
        // Arrange
        SetupQuiniela();
        SetMembership();
        AddPack(1, 3, openedAt: T0);
        AddPack(2, 5, openedAt: T0);
        AddPack(3, 4);
        AddPack(4, 7);

        // Act
        var result = await CreateApp().GetAlbumAsync(QuinielaId, UserId);

        // Assert
        result.Data.Packs.Select(p => p.Id).Should().Equal(4, 3, 2, 1);
        result.Data.Packs.First().WeekName.Should().Be("Jornada 7");
    }

    [Theory]
    [InlineData("OWNER", true)]
    [InlineData("ADMIN", true)]
    [InlineData("MEMBER", false)]
    public async Task Album_CanManage_OnlyForOwnerOrAdmin(string role, bool expected)
    {
        SetupQuiniela();
        SetMembership(role);

        var result = await CreateApp().GetAlbumAsync(QuinielaId, UserId);

        result.Data.CanManage.Should().Be(expected);
    }

    [Fact]
    public async Task Album_CollectorsExcludeInactiveMembersAndSortByCount()
    {
        // Arrange
        SetupQuiniela();
        SetMembership();
        AddMember(OtherMemberId, "Beto");
        AddMember(3, "Caro", active: false);
        AddCopy(MemberId, 1);
        AddCopy(MemberId, 61);
        AddCopy(OtherMemberId, 1);
        AddCopy(OtherMemberId, 2);
        AddCopy(OtherMemberId, 3);
        AddCopy(3, 4);
        AddCopy(3, 5);

        // Act
        var result = await CreateApp().GetAlbumAsync(QuinielaId, UserId);

        // Assert
        result.Data.Collectors.Select(c => c.Alias).Should().Equal("Beto", "Ana");
        result.Data.Collectors.Single(c => c.Alias == "Ana").IsCurrentUser.Should().BeTrue();
        result.Data.Collectors.Single(c => c.Alias == "Ana").RareOwned.Should().Be(1);
    }

    [Fact]
    public async Task RarerHolders_SameRarity_NotShown()
    {
        // Arrange: ambos tienen la común 5.
        SetupQuiniela();
        SetMembership();
        AddMember(OtherMemberId, "Beto");
        AddCopy(MemberId, 5);
        AddCopy(OtherMemberId, 5);

        // Act
        var result = await CreateApp().GetAlbumAsync(QuinielaId, UserId);

        // Assert
        result.Data.Cards.Single(c => c.Number == 5).RarerHolders.Should().BeEmpty();
    }

    [Fact]
    public async Task RarerHolders_HigherRarity_Shown()
    {
        // Arrange: el usuario tiene la común 8; Beto tiene su arte completo (61).
        SetupQuiniela();
        SetMembership();
        AddMember(OtherMemberId, "Beto", avatarUrl: "https://img/beto.png");
        AddCopy(MemberId, 8);
        AddCopy(OtherMemberId, 61);

        // Act
        var result = await CreateApp().GetAlbumAsync(QuinielaId, UserId);

        // Assert
        var holders = result.Data.Cards.Single(c => c.Number == 8).RarerHolders;
        holders.Should().ContainSingle();
        holders[0].Alias.Should().Be("Beto");
        holders[0].Rarity.Should().Be("FULL_ART");
        holders[0].AvatarUrl.Should().Be("https://img/beto.png");
    }

    [Fact]
    public async Task RarerHolders_UserWithoutCopy_OtherWithOnlyCommon_NotShown()
    {
        // Arrange: el usuario no tiene la 8 y Beto solo tiene la común: no es más rara que común.
        SetupQuiniela();
        SetMembership();
        AddMember(OtherMemberId, "Beto");
        AddCopy(OtherMemberId, 8);

        // Act
        var result = await CreateApp().GetAlbumAsync(QuinielaId, UserId);

        // Assert
        result.Data.Cards.Single(c => c.Number == 8).RarerHolders.Should().BeEmpty();
    }

    [Fact]
    public async Task RarerHolders_UserWithoutCopy_OtherWithRare_Shown()
    {
        // Arrange
        SetupQuiniela();
        SetMembership();
        AddMember(OtherMemberId, "Beto");
        AddCopy(OtherMemberId, 61);

        // Act
        var result = await CreateApp().GetAlbumAsync(QuinielaId, UserId);

        // Assert
        result.Data.Cards.Single(c => c.Number == 8).RarerHolders.Should().ContainSingle(h => h.Alias == "Beto");
    }

    [Fact]
    public async Task RarerHolders_InactiveMember_NotShown()
    {
        // Arrange
        SetupQuiniela();
        SetMembership();
        AddMember(OtherMemberId, "Beto", active: false);
        AddCopy(OtherMemberId, 61);

        // Act
        var result = await CreateApp().GetAlbumAsync(QuinielaId, UserId);

        // Assert
        result.Data.Cards.Single(c => c.Number == 8).RarerHolders.Should().BeEmpty();
    }

    [Fact]
    public async Task Album_RareCardWithoutOwnImage_UsesTheBaseCardImage()
    {
        // Arrange: solo la carta 8 tiene imagen.
        SetupQuiniela();
        SetMembership();
        _imageInfos.Add(new CardImageInfo(8, "Autor", "CC BY-SA", null));

        // Act
        var result = await CreateApp().GetAlbumAsync(QuinielaId, UserId);

        // Assert
        var rare = result.Data.Cards.Single(c => c.Number == 61);
        rare.HasImage.Should().BeTrue();
        rare.ImageCredit.Should().Be("Autor · CC BY-SA");
        result.Data.Cards.Single(c => c.Number == 9).HasImage.Should().BeFalse();
        result.Data.Cards.Single(c => c.Number == 9).ImageCredit.Should().BeNull();
    }

    [Fact]
    public async Task Album_ImageCredit_OmitsEmptyParts()
    {
        // Arrange: sin autor, solo la licencia.
        SetupQuiniela();
        SetMembership();
        _imageInfos.Add(new CardImageInfo(8, null, "CC0", null));

        // Act
        var result = await CreateApp().GetAlbumAsync(QuinielaId, UserId);

        // Assert
        result.Data.Cards.Single(c => c.Number == 8).ImageCredit.Should().Be("CC0");
    }

    // ---------------- Abrir sobre ----------------

    [Fact]
    public async Task Open_QuinielaMissing_Fails()
    {
        var result = await CreateApp().OpenPackAsync(QuinielaId, 1, UserId);

        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("La quiniela no existe.");
    }

    [Fact]
    public async Task Open_NotMember_Fails()
    {
        SetupQuiniela();

        var result = await CreateApp().OpenPackAsync(QuinielaId, 1, UserId);

        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("No eres miembro de esta quiniela.");
    }

    [Theory]
    [InlineData(false, "mex.1")]
    [InlineData(true, "mex.2")]
    public async Task Open_CardsOffOrNotEligible_Fails(bool cardsEnabled, string leagueCode)
    {
        SetupQuiniela(cardsEnabled: cardsEnabled, leagueCode: leagueCode);
        SetMembership();
        AddPack(1, 3);

        var result = await CreateApp().OpenPackAsync(QuinielaId, 1, UserId);

        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("Las cartas no están activadas en esta quiniela.");
    }

    [Fact]
    public async Task Open_PackOfAnotherMemberOrMissing_FailsTheSameWay()
    {
        // Arrange: el sobre 9 es de otro miembro.
        SetupQuiniela();
        SetMembership();
        AddPack(9, 3, memberId: OtherMemberId);

        // Act
        var other = await CreateApp().OpenPackAsync(QuinielaId, 9, UserId);
        var missing = await CreateApp().OpenPackAsync(QuinielaId, 99, UserId);

        // Assert
        other.Message.Should().Be("El sobre no existe.");
        missing.Message.Should().Be("El sobre no existe.");
        missing.isSuccess.Should().BeFalse();
        other.isSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task Open_NewPack_SavesFiveCardsWithSlotsAndIsNew()
    {
        // Arrange: tiene la común 1; el azar elige siempre la primera opción disponible.
        SetupQuiniela();
        SetMembership();
        AddPack(10, 3);
        AddCopy(MemberId, 1);
        IReadOnlyList<MemberCard>? saved = null;
        _cards.Setup(c => c.TryOpenPackAsync(10, It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<MemberCard>>(), It.IsAny<CancellationToken>()))
            .Callback<int, DateTime, IReadOnlyList<MemberCard>, CancellationToken>((_, _, cards, _) => saved = cards.ToList())
            .ReturnsAsync(true);

        // Act
        var result = await CreateApp().OpenPackAsync(QuinielaId, 10, UserId);

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Data.PackId.Should().Be(10);
        result.Data.WeekName.Should().Be("Jornada 3");
        result.Data.Cards.Select(c => c.Slot).Should().Equal(1, 2, 3, 4, 5);
        result.Data.Cards.Select(c => c.Card.Number).Should().OnlyHaveUniqueItems();
        result.Data.Cards.All(c => c.IsNew == (c.Card.Number != 1)).Should().BeTrue();
        saved.Should().NotBeNull();
        saved!.Select(c => c.CardNumber).Should().Equal(result.Data.Cards.Select(c => c.Card.Number));
        saved.Should().OnlyContain(c => c.Active);
        saved.Should().OnlyContain(c => c.MemberId == MemberId);
        saved.Should().OnlyContain(c => c.QuinielaId == QuinielaId);
        result.Data.Cards.Single(c => c.Card.Number == 1).Card.Copies.Should().Be(2);
        _cards.Verify(c => c.TryOpenPackAsync(10, It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<MemberCard>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Open_AfterFiveCommonPacks_FifthCardIsRareFromTheStreak()
    {
        // Arrange: cinco sobres seguidos sin rara; el azar siempre devuelve 0.
        SetupQuiniela();
        SetMembership();
        for (var i = 0; i < 5; i++)
            AddPack(20 + i, i + 1, openedAt: T0.AddDays(i), numbers: new[] { i + 1 });
        AddPack(30, 6);
        _cards.Setup(c => c.TryOpenPackAsync(30, It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<MemberCard>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        var result = await CreateApp().OpenPackAsync(QuinielaId, 30, UserId);

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Data.Cards.Single(c => c.Slot == 5).Card.Rarity.Should().Be("FULL_ART");
    }

    [Fact]
    public async Task Open_AlreadyOpened_ReturnsStoredContentWithoutDrawing()
    {
        // Arrange: el sobre ya tiene la carta 61 guardada; sortear sería un error.
        SetupQuiniela();
        SetMembership();
        AddPack(11, 2, openedAt: T0, numbers: new[] { 61 });
        _rng = _ => throw new InvalidOperationException("No debe sortear un sobre ya abierto.");

        // Act
        var result = await CreateApp().OpenPackAsync(QuinielaId, 11, UserId);

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Data.Cards.Should().ContainSingle();
        result.Data.Cards[0].Card.Number.Should().Be(61);
        result.Data.Cards[0].Card.Rarity.Should().Be("FULL_ART");
        _cards.Verify(c => c.TryOpenPackAsync(It.IsAny<int>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<MemberCard>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Open_LostRace_ReturnsWhatTheOtherRequestSaved()
    {
        // Arrange: al intentar guardar, otra petición ya abrió el sobre con 9 a 13.
        SetupQuiniela();
        SetMembership();
        var pack = AddPack(12, 6);
        _cards.Setup(c => c.TryOpenPackAsync(12, It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<MemberCard>>(), It.IsAny<CancellationToken>()))
            .Callback(() =>
            {
                pack.OpenedAt = T0;
                pack.Cards = Enumerable.Range(1, 5)
                    .Select(i => new MemberCard { CardPackId = 12, Slot = i, CardNumber = 8 + i, QuinielaId = QuinielaId, MemberId = MemberId, IsNew = true })
                    .ToList();
            })
            .ReturnsAsync(false);

        // Act
        var result = await CreateApp().OpenPackAsync(QuinielaId, 12, UserId);

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Data.Cards.Select(c => c.Card.Number).Should().Equal(9, 10, 11, 12, 13);
        _cards.Verify(c => c.TryOpenPackAsync(12, It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<MemberCard>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    // ---------------- Encender y apagar ----------------

    [Fact]
    public async Task SetEnabled_QuinielaMissing_Fails()
    {
        var result = await CreateApp().SetEnabledAsync(QuinielaId, UserId, true);

        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("La quiniela no existe.");
    }

    [Fact]
    public async Task SetEnabled_PlainMember_Fails()
    {
        // Arrange
        var quiniela = SetupQuiniela(cardsEnabled: false);
        SetMembership("MEMBER");

        // Act
        var result = await CreateApp().SetEnabledAsync(QuinielaId, UserId, true);

        // Assert
        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("Solo el Owner o un Admin puede activar las cartas.");
        quiniela.CardsEnabled.Should().BeFalse();
        _quinielas.Verify(q => q.UpdateAsync(It.IsAny<Quiniela>()), Times.Never);
    }

    [Fact]
    public async Task SetEnabled_NotEligible_Fails()
    {
        SetupQuiniela(cardsEnabled: false, leagueCode: "mex.2");
        SetMembership("OWNER");

        var result = await CreateApp().SetEnabledAsync(QuinielaId, UserId, true);

        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("Las cartas solo están disponibles en quinielas de Liga MX con temporada.");
        _quinielas.Verify(q => q.UpdateAsync(It.IsAny<Quiniela>()), Times.Never);
    }

    [Fact]
    public async Task SetEnabled_Archived_Fails()
    {
        SetupQuiniela(cardsEnabled: false, archived: true);
        SetMembership("OWNER");

        var result = await CreateApp().SetEnabledAsync(QuinielaId, UserId, true);

        result.isSuccess.Should().BeFalse();
        result.Message.Should().Be("La quiniela está archivada.");
    }

    [Fact]
    public async Task SetEnabled_Owner_EnablesAndPersists()
    {
        // Arrange
        var quiniela = SetupQuiniela(cardsEnabled: false);
        SetMembership("OWNER");

        // Act
        var result = await CreateApp().SetEnabledAsync(QuinielaId, UserId, true);

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Data.Should().BeTrue();
        quiniela.CardsEnabled.Should().BeTrue();
        _quinielas.Verify(q => q.UpdateAsync(quiniela), Times.Once);
    }

    [Fact]
    public async Task SetEnabled_Disable_AlwaysAllowedForAManagerEvenIfArchivedOrNotEligible()
    {
        // Arrange
        var quiniela = SetupQuiniela(cardsEnabled: true, leagueCode: "mex.2", archived: true);
        SetMembership("ADMIN");

        // Act
        var result = await CreateApp().SetEnabledAsync(QuinielaId, UserId, false);

        // Assert
        result.isSuccess.Should().BeTrue();
        quiniela.CardsEnabled.Should().BeFalse();
    }

    [Fact]
    public async Task SetEnabled_GlobalAdminWithoutMembership_Succeeds()
    {
        // Arrange: no es miembro, pero es ADMIN global.
        var quiniela = SetupQuiniela(cardsEnabled: false);
        SetUserRole("ADMIN");

        // Act
        var result = await CreateApp().SetEnabledAsync(QuinielaId, UserId, true);

        // Assert
        result.isSuccess.Should().BeTrue();
        quiniela.CardsEnabled.Should().BeTrue();
    }

    // ---------------- Imágenes ----------------

    [Fact]
    public async Task GetImage_OwnImage_ReturnsIt()
    {
        // Arrange
        var bytes = new byte[] { 1, 2, 3 };
        _cards.Setup(c => c.GetImageAsync(8, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CardImageContent("image/webp", bytes));

        // Act
        var image = await CreateApp().GetImageAsync(8, false);

        // Assert
        image.Should().NotBeNull();
        image!.ContentType.Should().Be("image/webp");
        image.Data.Should().Equal(bytes);
    }

    [Fact]
    public async Task GetImage_RareWithoutOwnImage_FallsBackToTheBaseCard()
    {
        // Arrange: la 61 no tiene imagen; la 8 sí.
        var bytes = new byte[] { 9 };
        _cards.Setup(c => c.GetImageAsync(61, true, It.IsAny<CancellationToken>())).ReturnsAsync((CardImageContent?)null);
        _cards.Setup(c => c.GetImageAsync(8, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CardImageContent("image/jpeg", bytes));

        // Act
        var image = await CreateApp().GetImageAsync(61, true);

        // Assert
        image.Should().NotBeNull();
        image!.Data.Should().Equal(bytes);
        image.ContentType.Should().Be("image/jpeg");
    }

    [Fact]
    public async Task GetImage_NoImageAnywhere_ReturnsNull()
    {
        // Act: ninguna imagen en la 61 ni en la 8.
        var image = await CreateApp().GetImageAsync(61, false);

        // Assert
        image.Should().BeNull();
    }

    [Fact]
    public async Task GetImage_UnknownNumber_ReturnsNullWithoutQuerying()
    {
        var image = await CreateApp().GetImageAsync(0, false);

        image.Should().BeNull();
        _cards.Verify(c => c.GetImageAsync(It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---------------- Efectos y sobres de «Figura de la jornada» (SPEC-032, entrega 2, §6.7) ----------------

    [Fact]
    public async Task Album_CartaTraeSuClaveDeEfectoYCuentaCopiasUsadas()
    {
        SetupQuiniela();
        SetMembership();
        var number = CardCatalog.All.First(d => d.EffectKey == "paraguas").Number;
        _copies.Add(new MemberCard { Id = 11, MemberId = MemberId, CardNumber = number, QuinielaId = QuinielaId, Active = true });
        _copies.Add(new MemberCard { Id = 12, MemberId = MemberId, CardNumber = number, QuinielaId = QuinielaId, Active = true });
        _uses.Add(new CardUse { Id = 1, QuinielaId = QuinielaId, MemberId = MemberId, WeekId = 5, MemberCardId = 11, EffectKey = "paraguas", Active = true });

        var result = await CreateApp().GetAlbumAsync(QuinielaId, UserId);

        result.isSuccess.Should().BeTrue();
        var card = result.Data!.Cards.Single(c => c.Number == number);
        card.EffectKey.Should().Be("paraguas");
        card.Copies.Should().Be(2);
        card.UsedCopies.Should().Be(1);
    }

    [Fact]
    public async Task Album_SinRepositorioDeUsos_NingunaCopiaUsada()
    {
        SetupQuiniela();
        SetMembership();
        _uow.SetupGet(u => u.CardUses).Returns((ICardUseRepository?)null!);
        var number = CardCatalog.All.First(d => d.EffectKey == "paraguas").Number;
        _copies.Add(new MemberCard { Id = 11, MemberId = MemberId, CardNumber = number, QuinielaId = QuinielaId, Active = true });

        var result = await CreateApp().GetAlbumAsync(QuinielaId, UserId);

        result.isSuccess.Should().BeTrue();
        result.Data!.Cards.Single(c => c.Number == number).UsedCopies.Should().Be(0);
    }

    [Fact]
    public async Task Album_SobreMvpLlevaElPremioEnSuNombre()
    {
        SetupQuiniela();
        SetMembership();
        var pack = AddPack(1, 5);
        pack.Kind = CardPack.KindMvp;

        var result = await CreateApp().GetAlbumAsync(QuinielaId, UserId);

        result.Data!.Packs.Should().ContainSingle()
            .Which.WeekName.Should().Be("Figura de la jornada · Jornada 5");
    }

    [Fact]
    public async Task Album_SobreSemanalConservaElNombreDeLaJornada()
    {
        SetupQuiniela();
        SetMembership();
        AddPack(1, 5);

        var result = await CreateApp().GetAlbumAsync(QuinielaId, UserId);

        result.Data!.Packs.Should().ContainSingle().Which.WeekName.Should().Be("Jornada 5");
    }

    [Fact]
    public async Task Album_FiguraDeLaJornadaGanaSobreMvpUnaSolaVez()
    {
        SetupQuiniela();
        SetMembership();
        _mvpWeeks = new[] { 5 };

        await CreateApp().GetAlbumAsync(QuinielaId, UserId);

        _cards.Verify(c => c.TryAddPackAsync(
            It.Is<CardPack>(p => p.Kind == CardPack.KindMvp && p.WeekId == 5 && p.MemberId == MemberId && p.QuinielaId == QuinielaId),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Album_SinFiguraDeLaJornada_NoGanaSobreMvp()
    {
        SetupQuiniela();
        SetMembership();

        await CreateApp().GetAlbumAsync(QuinielaId, UserId);

        _cards.Verify(c => c.TryAddPackAsync(It.Is<CardPack>(p => p.Kind == CardPack.KindMvp), It.IsAny<CancellationToken>()), Times.Never);
    }
}
