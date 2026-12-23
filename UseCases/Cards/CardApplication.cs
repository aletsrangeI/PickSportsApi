using Common;
using Domain.Cards;
using Domain.Entities;
using Domain.Enums;
using DTO.Cards;
using Interface.Persistence;
using Interface.UseCases;

namespace UseCases.Cards;

/// <summary>SPEC-032: álbum, apertura de sobres, encendido de las cartas e imágenes.</summary>
public class CardApplication : ICardApplication
{
    private const string QuinielaNotFound = "La quiniela no existe.";
    private const string NotMember = "No eres miembro de esta quiniela.";
    private const string CardsDisabled = "Las cartas no están activadas en esta quiniela.";
    private const string PackNotFound = "El sobre no existe.";
    private const string CouldNotOpen = "No se pudo abrir el sobre.";
    private const string NoPermission = "Solo el Owner o un Admin puede activar las cartas.";
    private const string NotEligible = "Las cartas solo están disponibles en quinielas de Liga MX con temporada.";
    private const string Archived = "La quiniela está archivada.";

    private readonly IUnitOfWork _unitOfWork;
    private readonly CardPackEngine _engine;
    private readonly ICardRandom _random;

    public CardApplication(IUnitOfWork unitOfWork, CardPackEngine engine, ICardRandom random)
    {
        _unitOfWork = unitOfWork;
        _engine = engine;
        _random = random;
    }

    public async Task<Response<CardAlbumDto>> GetAlbumAsync(int quinielaId, int userId, CancellationToken ct = default)
    {
        var quiniela = await _unitOfWork.Quinielas.GetAsync(quinielaId);
        if (quiniela == null) return Fail<CardAlbumDto>(QuinielaNotFound);

        var membership = await _unitOfWork.QuinielaMembers.GetMembershipAsync(quinielaId, userId);
        if (membership == null || !membership.Active) return Fail<CardAlbumDto>(NotMember);

        var league = await LoadLeagueAsync(quiniela);
        var eligible = IsEligible(quiniela, league);
        var canManage = eligible && IsOpen(quiniela) && await HasManageRoleAsync(userId, membership);

        var dto = NewAlbum(eligible, canManage);
        dto.CardsEnabled = eligible && quiniela.CardsEnabled;
        if (!dto.CardsEnabled) return Ok(dto);

        // Quinielas archivadas no ganan sobres nuevos, pero los existentes se ven y se abren.
        if (IsOpen(quiniela))
            await EarnPacksAsync(quinielaId, quiniela.SeasonId!.Value, membership.Id, league!.WeeksCount, ct);

        var packs = await _unitOfWork.Cards.GetMemberPacksAsync(quinielaId, membership.Id, ct);
        var snapshot = await LoadSnapshotAsync(quinielaId, membership.Id, ct);

        dto.Packs = packs
            .OrderBy(p => p.OpenedAt != null)
            .ThenByDescending(p => p.Week.WeekNumber)
            .Select(p => new CardPackDto { Id = p.Id, WeekId = p.WeekId, WeekName = PackWeekName(p), OpenedAt = p.OpenedAt })
            .ToList();
        dto.Cards = CardCatalog.All.Select(d => ToCardDto(d, snapshot)).ToList();
        dto.Collectors = BuildCollectors(snapshot);

        var (baseOwned, rareOwned) = OwnedCounts(snapshot.CopiesOf(membership.Id));
        dto.BaseOwned = baseOwned;
        dto.RareOwned = rareOwned;

        return Ok(dto);
    }

    public async Task<Response<OpenedPackDto>> OpenPackAsync(int quinielaId, int packId, int userId, CancellationToken ct = default)
    {
        var quiniela = await _unitOfWork.Quinielas.GetAsync(quinielaId);
        if (quiniela == null) return Fail<OpenedPackDto>(QuinielaNotFound);

        var membership = await _unitOfWork.QuinielaMembers.GetMembershipAsync(quinielaId, userId);
        if (membership == null || !membership.Active) return Fail<OpenedPackDto>(NotMember);

        var league = await LoadLeagueAsync(quiniela);
        if (!quiniela.CardsEnabled || !IsEligible(quiniela, league)) return Fail<OpenedPackDto>(CardsDisabled);

        // Solo sus sobres: un sobre ajeno no aparece y responde igual que uno inexistente.
        var packs = await _unitOfWork.Cards.GetMemberPacksAsync(quinielaId, membership.Id, ct);
        var pack = packs.FirstOrDefault(p => p.Id == packId);
        if (pack == null) return Fail<OpenedPackDto>(PackNotFound);

        var snapshot = await LoadSnapshotAsync(quinielaId, membership.Id, ct);

        // Reabrir devuelve lo guardado: el contenido se genera una sola vez.
        if (pack.OpenedAt != null)
            return Ok(BuildOpenedPack(pack, snapshot, pack.Cards));

        var ownedBefore = snapshot.CopiesOf(membership.Id).Select(c => c.CardNumber).ToHashSet();
        var numbers = _engine.Draw(ownedBefore, CardPackEngine.PacksSinceRare(packs), _random);

        var cards = numbers.Select((number, index) => new MemberCard
        {
            CardPackId = pack.Id,
            Slot = index + 1,
            QuinielaId = quinielaId,
            MemberId = membership.Id,
            CardNumber = number,
            // Solo la primera aparición cuenta como nueva, y solo si el miembro no la tenía.
            IsNew = !ownedBefore.Contains(number) && !numbers.Take(index).Contains(number),
            Active = true
        }).ToList();

        if (!await _unitOfWork.Cards.TryOpenPackAsync(pack.Id, DateTime.UtcNow, cards, ct))
        {
            // Otra petición abrió el sobre antes: se devuelve lo que quedó guardado.
            var saved = (await _unitOfWork.Cards.GetMemberPacksAsync(quinielaId, membership.Id, ct))
                .FirstOrDefault(p => p.Id == packId);
            if (saved == null) return Fail<OpenedPackDto>(PackNotFound);
            if (saved.OpenedAt == null) return Fail<OpenedPackDto>(CouldNotOpen);

            var fresh = await LoadSnapshotAsync(quinielaId, membership.Id, ct);
            return Ok(BuildOpenedPack(saved, fresh, saved.Cards));
        }

        snapshot.Add(cards);
        return Ok(BuildOpenedPack(pack, snapshot, cards));
    }

    public async Task<Response<bool>> SetEnabledAsync(int quinielaId, int userId, bool enabled, CancellationToken ct = default)
    {
        var quiniela = await _unitOfWork.Quinielas.GetAsync(quinielaId);
        if (quiniela == null) return Fail<bool>(QuinielaNotFound);

        var membership = await _unitOfWork.QuinielaMembers.GetMembershipAsync(quinielaId, userId);
        if (!await HasManageRoleAsync(userId, membership)) return Fail<bool>(NoPermission);

        // Apagar siempre se permite a quien tiene permiso; encender exige elegibilidad y quiniela abierta.
        if (enabled)
        {
            var league = await LoadLeagueAsync(quiniela);
            if (!IsEligible(quiniela, league)) return Fail<bool>(NotEligible);
            if (!IsOpen(quiniela)) return Fail<bool>(Archived);
        }

        quiniela.CardsEnabled = enabled;
        await _unitOfWork.Quinielas.UpdateAsync(quiniela);

        return Ok(enabled, enabled ? "Cartas activadas." : "Cartas desactivadas.");
    }

    public async Task<CardImageDto?> GetImageAsync(int cardNumber, bool thumbnail, CancellationToken ct = default)
    {
        if (!CardCatalog.Exists(cardNumber)) return null;

        var content = await _unitOfWork.Cards.GetImageAsync(cardNumber, thumbnail, ct);

        var baseNumber = CardCatalog.Get(cardNumber).BaseNumber;
        if (content == null && baseNumber != cardNumber)
            content = await _unitOfWork.Cards.GetImageAsync(baseNumber, thumbnail, ct);

        return content == null ? null : new CardImageDto(content.ContentType, content.Data);
    }

    /// <summary>
    /// Gana los sobres de las jornadas llenas a mano que aún no tienen sobre (WEEK) y los de «Figura de la jornada» (MVP).
    /// </summary>
    private async Task EarnPacksAsync(int quinielaId, int seasonId, int membershipId, int weeksCount, CancellationToken ct)
    {
        var weekIds = await _unitOfWork.Cards.GetWeekIdsEarningPackAsync(quinielaId, membershipId, seasonId, weeksCount, ct);
        foreach (var weekId in weekIds)
        {
            await _unitOfWork.Cards.TryAddPackAsync(new CardPack
            {
                QuinielaId = quinielaId,
                MemberId = membershipId,
                WeekId = weekId,
                SetCode = CardCatalog.SetCode,
                Kind = CardPack.KindWeek,
                Active = true
            }, ct);
        }

        var mvpWeekIds = await _unitOfWork.Cards.GetWeekIdsEarningMvpPackAsync(quinielaId, membershipId, seasonId, ct)
                         ?? Array.Empty<int>();
        foreach (var weekId in mvpWeekIds)
        {
            await _unitOfWork.Cards.TryAddPackAsync(new CardPack
            {
                QuinielaId = quinielaId,
                MemberId = membershipId,
                WeekId = weekId,
                SetCode = CardCatalog.SetCode,
                Kind = CardPack.KindMvp,
                Active = true
            }, ct);
        }
    }

    private async Task<AlbumSnapshot> LoadSnapshotAsync(int quinielaId, int membershipId, CancellationToken ct)
    {
        var members = (await _unitOfWork.QuinielaMembers.GetMembersAsync(quinielaId))
            .Where(m => m.Active)
            .ToList();
        var copies = await _unitOfWork.Cards.GetQuinielaCardsAsync(quinielaId, ct);
        var images = await _unitOfWork.Cards.GetImageInfosAsync(ct);

        // SPEC-032 entrega 2: copias ya usadas (CardUse activo). Sin repositorio de usos, ninguna está usada.
        var usedCopyIds = _unitOfWork.CardUses == null
            ? Enumerable.Empty<int>()
            : (await _unitOfWork.CardUses.GetMemberUsesAsync(quinielaId, membershipId, ct) ?? Array.Empty<CardUse>())
                .Select(u => u.MemberCardId);

        return new AlbumSnapshot(membershipId, members, copies, images, usedCopyIds);
    }

    private async Task<League?> LoadLeagueAsync(Quiniela quiniela) =>
        quiniela.LeagueId is int leagueId ? await _unitOfWork.Leagues.GetAsync(leagueId) : null;

    /// <summary>Permiso para encender o apagar: OWNER o ADMIN de la quiniela (activos), o ADMIN global.</summary>
    private async Task<bool> HasManageRoleAsync(int userId, QuinielaMember? membership)
    {
        if (membership is { Active: true, Role: "OWNER" or "ADMIN" }) return true;

        var user = await _unitOfWork.Users.GetAsync(userId);
        return user?.Role == "ADMIN";
    }

    /// <summary>Quiniela que puede usar cartas: deportiva, Liga MX y con temporada. Lo comparten las cartas de SPEC-032.</summary>
    internal static bool IsEligible(Quiniela quiniela, League? league) =>
        quiniela.QuinielaType == QuinielaType.Sports
        && quiniela.SeasonId != null
        && league?.Code == CardCatalog.LeagueCode;

    /// <summary>Quiniela activa y sin archivar.</summary>
    internal static bool IsOpen(Quiniela quiniela) => quiniela.IsActive && quiniela.ArchivedAt == null;

    /// <summary>Nombre del sobre: los de «Figura de la jornada» llevan el premio en el nombre.</summary>
    private static string PackWeekName(CardPack pack) =>
        pack.Kind == CardPack.KindMvp
            ? $"Figura de la jornada · {pack.Week.DisplayName}"
            : pack.Week.DisplayName;

    private static CardAlbumDto NewAlbum(bool eligible, bool canManage) => new()
    {
        IsEligible = eligible,
        CanManage = canManage,
        SetCode = CardCatalog.SetCode,
        SetName = CardCatalog.SetName,
        BaseTotal = CardCatalog.BaseTotal,
        RareTotal = CardCatalog.All.Count - CardCatalog.BaseTotal
    };

    private static OpenedPackDto BuildOpenedPack(CardPack pack, AlbumSnapshot snapshot, IEnumerable<MemberCard> cards) => new()
    {
        PackId = pack.Id,
        WeekName = PackWeekName(pack),
        Cards = cards
            .OrderBy(c => c.Slot)
            .Select(c => new OpenedCardDto
            {
                Slot = c.Slot,
                IsNew = c.IsNew,
                Card = ToCardDto(CardCatalog.Get(c.CardNumber), snapshot)
            })
            .ToList()
    };

    private static CardDto ToCardDto(CardDefinition def, AlbumSnapshot snapshot)
    {
        var effect = CardCatalog.GetEffect(def.EffectKey);
        var image = snapshot.ImageFor(def);

        return new CardDto
        {
            Number = def.Number,
            BaseNumber = def.BaseNumber,
            Name = def.Name,
            Rarity = CardCatalog.RarityCode(def.Rarity),
            EffectKey = def.EffectKey,
            EffectName = effect.Name,
            EffectText = effect.Text,
            Flavor = def.Flavor,
            Shout = def.Shout,
            Copies = snapshot.CopiesOf(snapshot.UserMemberId).Count(c => c.CardNumber == def.Number),
            UsedCopies = snapshot.CopiesOf(snapshot.UserMemberId)
                .Count(c => c.CardNumber == def.Number && snapshot.IsUsed(c)),
            HasImage = image != null,
            ImageCredit = image == null ? null : CreditOf(image),
            RarerHolders = def.Rarity == CardRarity.Common
                ? BuildRarerHolders(def.Number, snapshot)
                : new List<CardHolderDto>()
        };
    }

    /// <summary>Otros miembros activos con una versión más rara (y mayor que común) que la mejor del usuario.</summary>
    private static List<CardHolderDto> BuildRarerHolders(int commonNumber, AlbumSnapshot snapshot)
    {
        var mine = BestRarity(snapshot.CopiesOf(snapshot.UserMemberId), commonNumber);

        return snapshot.ActiveMembers
            .Where(m => m.Id != snapshot.UserMemberId)
            .Select(m => (Member: m, Best: BestRarity(snapshot.CopiesOf(m.Id), commonNumber)))
            .Where(x => x.Best > mine && x.Best > (int)CardRarity.Common)
            .OrderByDescending(x => x.Best)
            .ThenBy(x => x.Member.Alias, StringComparer.CurrentCultureIgnoreCase)
            .Select(x => new CardHolderDto
            {
                Alias = x.Member.Alias,
                AvatarUrl = x.Member.User?.AvatarUrl,
                Rarity = CardCatalog.RarityCode((CardRarity)x.Best)
            })
            .ToList();
    }

    /// <summary>Mejor rareza (valor del enum) de las copias de esa carta base; -1 si no hay ninguna.</summary>
    private static int BestRarity(IEnumerable<MemberCard> copies, int baseNumber)
    {
        var best = -1;
        foreach (var copy in copies)
        {
            if (!CardCatalog.Exists(copy.CardNumber)) continue;
            var def = CardCatalog.Get(copy.CardNumber);
            if (def.BaseNumber == baseNumber && (int)def.Rarity > best) best = (int)def.Rarity;
        }
        return best;
    }

    private static List<CardCollectorDto> BuildCollectors(AlbumSnapshot snapshot) =>
        snapshot.ActiveMembers
            .Select(m =>
            {
                var (baseOwned, rareOwned) = OwnedCounts(snapshot.CopiesOf(m.Id));
                return new CardCollectorDto
                {
                    MemberId = m.Id,
                    Alias = m.Alias,
                    AvatarUrl = m.User?.AvatarUrl,
                    BaseOwned = baseOwned,
                    RareOwned = rareOwned,
                    IsCurrentUser = m.Id == snapshot.UserMemberId
                };
            })
            .OrderByDescending(c => c.BaseOwned)
            .ThenByDescending(c => c.RareOwned)
            .ThenBy(c => c.Alias, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    /// <summary>Números distintos de la base (1 a 60) y de las raras (61 en adelante).</summary>
    private static (int Base, int Rare) OwnedCounts(IEnumerable<MemberCard> copies)
    {
        var numbers = copies.Select(c => c.CardNumber).Distinct().ToList();
        return (numbers.Count(n => n <= CardCatalog.BaseTotal), numbers.Count(n => n > CardCatalog.BaseTotal));
    }

    /// <summary>Crédito «Autor · Licencia» omitiendo lo vacío; null si no hay nada.</summary>
    private static string? CreditOf(CardImageInfo info)
    {
        var parts = new[] { info.Author, info.License }
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    private static Response<T> Fail<T>(string message) => new() { isSuccess = false, Message = message };

    private static Response<T> Ok<T>(T data, string message = "") => new() { isSuccess = true, Message = message, Data = data };

    /// <summary>
    /// Datos de un álbum leídos una vez por petición: copias de la quiniela, miembros activos e imágenes.
    /// Al abrir un sobre se añaden sus cartas para que el conteo de copias incluya las de ese sobre.
    /// </summary>
    private sealed class AlbumSnapshot
    {
        private readonly Dictionary<int, List<MemberCard>> _copiesByMember;
        private readonly Dictionary<int, CardImageInfo> _imagesByNumber;
        private readonly HashSet<int> _usedCopyIds;

        public AlbumSnapshot(
            int userMemberId,
            IReadOnlyList<QuinielaMember> activeMembers,
            IEnumerable<MemberCard> copies,
            IEnumerable<CardImageInfo> images,
            IEnumerable<int> usedCopyIds)
        {
            UserMemberId = userMemberId;
            ActiveMembers = activeMembers;
            _copiesByMember = copies
                .GroupBy(c => c.MemberId)
                .ToDictionary(g => g.Key, g => g.ToList());
            _imagesByNumber = images.ToDictionary(i => i.CardNumber);
            _usedCopyIds = usedCopyIds.ToHashSet();
        }

        public int UserMemberId { get; }

        public IReadOnlyList<QuinielaMember> ActiveMembers { get; }

        public IReadOnlyList<MemberCard> CopiesOf(int memberId) =>
            _copiesByMember.TryGetValue(memberId, out var copies) ? copies : new List<MemberCard>();

        /// <summary>La copia tiene un uso activo de «Cartas» (entrega 2).</summary>
        public bool IsUsed(MemberCard copy) => _usedCopyIds.Contains(copy.Id);

        public void Add(IEnumerable<MemberCard> cards)
        {
            if (!_copiesByMember.TryGetValue(UserMemberId, out var mine))
            {
                mine = new List<MemberCard>();
                _copiesByMember[UserMemberId] = mine;
            }
            mine.AddRange(cards);
        }

        /// <summary>Imagen propia de la carta o, si no tiene, la de su carta base.</summary>
        public CardImageInfo? ImageFor(CardDefinition def)
        {
            if (_imagesByNumber.TryGetValue(def.Number, out var own)) return own;
            if (_imagesByNumber.TryGetValue(def.BaseNumber, out var fromBase)) return fromBase;
            return null;
        }
    }
}
