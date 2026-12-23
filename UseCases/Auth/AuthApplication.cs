using Common;
using Common.Security;
using Domain.Entities;
using DTO.Auth;
using Interface.Mapping;
using Interface.Persistence;
using Interface.Security;
using Interface.UseCases;
using Validator.Auth;

namespace UseCases.Auth;

public class AuthApplication : IAuthApplication
{
    /// <summary>Vida del refresh token; se renueva en cada refresh (sesion deslizante).</summary>
    private const int RefreshTokenLifetimeDays = 60;

    /// <summary>Tiempo en que se sigue aceptando el refresh token anterior tras una rotacion.</summary>
    private const int RefreshGraceSeconds = 60;

    /// <summary>Maximo de dispositivos con sesion abierta por usuario; al pasarse se descartan los menos usados.</summary>
    private const int MaxSessionsPerUser = 10;

    private readonly IUnitOfWork _unitOfWork;
    private readonly IJwtTokenGenerator _jwtTokenGenerator;
    private readonly PasswordHasher _passwordHasher;
    private readonly IAppMapper _mapper;
    private readonly RegisterRequestDtoValidator _registerValidator;
    private readonly LoginRequestDtoValidator _loginValidator;
    private readonly ClaimAccountRequestDtoValidator _claimValidator;
    private readonly IAvatarStorageService? _avatarStorageService;

    public AuthApplication(
        IUnitOfWork unitOfWork,
        IJwtTokenGenerator jwtTokenGenerator,
        PasswordHasher passwordHasher,
        IAppMapper mapper,
        RegisterRequestDtoValidator registerValidator,
        LoginRequestDtoValidator loginValidator,
        ClaimAccountRequestDtoValidator? claimValidator = null,
        IAvatarStorageService? avatarStorageService = null)
    {
        _unitOfWork = unitOfWork;
        _jwtTokenGenerator = jwtTokenGenerator;
        _passwordHasher = passwordHasher;
        _mapper = mapper;
        _registerValidator = registerValidator;
        _loginValidator = loginValidator;
        _claimValidator = claimValidator ?? new ClaimAccountRequestDtoValidator();
        _avatarStorageService = avatarStorageService;
    }

    public async Task<Response<AuthResponseDto>> RegisterAsync(RegisterRequestDto request)
    {
        var response = new Response<AuthResponseDto>();
        var validation = await _registerValidator.ValidateAsync(request);

        if (!validation.IsValid)
        {
            response.isSuccess = false;
            response.Message = "Errores de validación en el registro";
            response.Errors = validation.Errors;
            return response;
        }

        var normalizedEmail = request.Email.Trim().ToLower();
        var normalizedUsername = request.Username.Trim().ToLower();

        var existingEmail = await _unitOfWork.Users.GetByEmailAsync(normalizedEmail);
        if (existingEmail != null)
        {
            response.isSuccess = false;
            response.Message = "El correo electrónico ya se encuentra registrado.";
            return response;
        }

        var existingUsername = await _unitOfWork.Users.GetByUsernameAsync(normalizedUsername);
        if (existingUsername != null)
        {
            response.isSuccess = false;
            response.Message = "El nombre de usuario ya está en uso.";
            return response;
        }

        var hashedPassword = _passwordHasher.Hash(request.Password);
        var user = new User
        {
            Username = request.Username.Trim(),
            Email = normalizedEmail,
            PasswordHash = hashedPassword,
            DisplayName = string.IsNullOrWhiteSpace(request.DisplayName) ? request.Username.Trim() : request.DisplayName.Trim(),
            Role = "USER",
            Active = true,
            Created = DateTime.UtcNow
        };

        var inserted = await _unitOfWork.Users.InsertAsync(user);
        if (!inserted)
        {
            response.isSuccess = false;
            response.Message = "Error al guardar el usuario en la base de datos.";
            return response;
        }

        var token = _jwtTokenGenerator.GenerateToken(user);
        var refreshToken = await CreateSessionAsync(user);

        var userProfile = _mapper.Map<UserProfileDto>(user);

        response.isSuccess = true;
        response.Message = "Usuario registrado exitosamente.";
        response.Data = new AuthResponseDto
        {
            Token = token,
            RefreshToken = refreshToken,
            User = userProfile
        };

        return response;
    }

    public async Task<Response<AuthResponseDto>> LoginAsync(LoginRequestDto request)
    {
        var response = new Response<AuthResponseDto>();
        var validation = await _loginValidator.ValidateAsync(request);

        if (!validation.IsValid)
        {
            response.isSuccess = false;
            response.Message = "Datos de inicio de sesión incompletos.";
            response.Errors = validation.Errors;
            return response;
        }

        var identifier = request.Email.Trim().ToLower();
        var user = await _unitOfWork.Users.GetByEmailAsync(identifier) 
                   ?? await _unitOfWork.Users.GetByUsernameAsync(identifier);

        if (user != null && user.Email.EndsWith("@quiniela.local", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(user.Token))
            {
                user.Token = Guid.NewGuid().ToString("N");
                await _unitOfWork.Users.UpdateAsync(user);
                await _unitOfWork.Save();
            }

            response.isSuccess = false;
            response.Message = $"¡Hola {user.DisplayName ?? user.Username}! Tu cuenta ya está lista con tus aciertos acumulados, pero aún necesitas activarla para definir tu contraseña personal.";
            response.Errors = new List<FluentValidation.Results.ValidationFailure>
            {
                new("UNCLAIMED_ACCOUNT", user.Token ?? ""),
                new("Alias", user.DisplayName ?? user.Username)
            };
            return response;
        }

        if (user == null || !_passwordHasher.Check(request.Password, user.PasswordHash))
        {
            response.isSuccess = false;
            response.Message = "Credenciales incorrectas. Verifique su correo/usuario y contraseña.";
            return response;
        }

        var token = _jwtTokenGenerator.GenerateToken(user);
        var refreshToken = await CreateSessionAsync(user);

        var userProfile = _mapper.Map<UserProfileDto>(user);

        response.isSuccess = true;
        response.Message = "Inicio de sesión exitoso.";
        response.Data = new AuthResponseDto
        {
            Token = token,
            RefreshToken = refreshToken,
            User = userProfile
        };

        return response;
    }

    public async Task<Response<UserProfileDto>> GetCurrentUserAsync(int userId)
    {
        var response = new Response<UserProfileDto>();
        var user = await _unitOfWork.Users.GetAsync(userId);

        if (user == null || !user.Active)
        {
            response.isSuccess = false;
            response.Message = "Usuario no encontrado.";
            return response;
        }

        response.isSuccess = true;
        response.Message = "Perfil obtenido con éxito.";
        response.Data = _mapper.Map<UserProfileDto>(user);
        return response;
    }

    public async Task<Response<ClaimInfoDto>> GetClaimInfoAsync(string token)
    {
        var response = new Response<ClaimInfoDto>();
        if (string.IsNullOrWhiteSpace(token))
        {
            response.isSuccess = false;
            response.Message = "Token de activación no proporcionado.";
            return response;
        }

        var user = await _unitOfWork.Users.GetByTokenAsync(token.Trim());
        if (user == null)
        {
            response.isSuccess = false;
            response.Message = "El enlace de activación es inválido o ya ha sido utilizado.";
            return response;
        }

        bool isMigratedPlaceholder = user.Email.EndsWith("@quiniela.local", StringComparison.OrdinalIgnoreCase);
        if (!isMigratedPlaceholder)
        {
            response.isSuccess = false;
            response.Message = "Esta cuenta ya fue activada previamente. Por favor inicia sesión con tu correo.";
            response.Data = new ClaimInfoDto
            {
                Alias = user.DisplayName ?? user.Username,
                EmailPlaceholder = user.Email,
                IsAlreadyClaimed = true
            };
            return response;
        }

        var memberships = await _unitOfWork.QuinielaMembers.GetByUserIdAsync(user.Id);
        var primaryMembership = memberships.FirstOrDefault();

        response.isSuccess = true;
        response.Message = "Información de activación obtenida exitosamente.";
        response.Data = new ClaimInfoDto
        {
            Alias = primaryMembership?.Alias ?? user.DisplayName ?? user.Username,
            QuinielaName = primaryMembership?.Quiniela?.Name ?? "Quiniela PickSports",
            QuinielaId = primaryMembership?.QuinielaId ?? 0,
            TotalHits = primaryMembership?.TotalHits ?? 0,
            TotalUpsets = primaryMembership?.TotalUpsets ?? 0,
            CurrentStreak = primaryMembership?.CurrentStreak ?? 0,
            EmailPlaceholder = user.Email,
            IsAlreadyClaimed = false
        };

        return response;
    }

    public async Task<Response<AuthResponseDto>> ClaimAccountAsync(ClaimAccountRequestDto request)
    {
        var response = new Response<AuthResponseDto>();
        var validation = await _claimValidator.ValidateAsync(request);
        if (!validation.IsValid)
        {
            response.isSuccess = false;
            response.Message = "Errores de validación en la activación de cuenta.";
            response.Errors = validation.Errors;
            return response;
        }

        var user = await _unitOfWork.Users.GetByTokenAsync(request.Token.Trim());
        if (user == null)
        {
            response.isSuccess = false;
            response.Message = "El enlace de activación es inválido o ya expiró.";
            return response;
        }

        bool isMigratedPlaceholder = user.Email.EndsWith("@quiniela.local", StringComparison.OrdinalIgnoreCase);
        if (!isMigratedPlaceholder)
        {
            response.isSuccess = false;
            response.Message = "Esta cuenta ya ha sido activada previamente. Inicia sesión directamente.";
            return response;
        }

        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var existingUserWithEmail = await _unitOfWork.Users.GetByEmailAsync(normalizedEmail);

        if (existingUserWithEmail != null && existingUserWithEmail.Id != user.Id)
        {
            // El usuario ya había creado una cuenta previamente con este email:
            // Verificamos contraseña de esa cuenta para vincularle su historial
            if (!_passwordHasher.Check(request.Password, existingUserWithEmail.PasswordHash))
            {
                response.isSuccess = false;
                response.Message = "El correo ya está registrado con otra cuenta. Ingresa la contraseña correcta de dicha cuenta para vincular tu historial.";
                return response;
            }

            // Transferir membresías del usuario temporal al usuario existente
            var tempMemberships = await _unitOfWork.QuinielaMembers.GetByUserIdAsync(user.Id);
            foreach (var mem in tempMemberships)
            {
                var existingMembership = await _unitOfWork.QuinielaMembers.GetMembershipAsync(mem.QuinielaId, existingUserWithEmail.Id);
                if (existingMembership == null)
                {
                    var inactive = await _unitOfWork.QuinielaMembers.GetInactiveMembershipAsync(mem.QuinielaId, existingUserWithEmail.Id);
                    if (inactive != null)
                    {
                        await ReactivateWithHistoryAsync(inactive, mem);
                        continue;
                    }

                    mem.UserId = existingUserWithEmail.Id;
                    mem.User = existingUserWithEmail;
                    await _unitOfWork.QuinielaMembers.UpdateAsync(mem);
                }
            }

            // Desactivar usuario temporal
            user.Active = false;
            user.Token = null;
            await _unitOfWork.Users.UpdateAsync(user);
            await _unitOfWork.Save();

            var jwtToken = _jwtTokenGenerator.GenerateToken(existingUserWithEmail);
            var refreshToken = await CreateSessionAsync(existingUserWithEmail);

            var userProfile = _mapper.Map<UserProfileDto>(existingUserWithEmail);

            response.isSuccess = true;
            response.Message = "¡Historial vinculado exitosamente a tu cuenta existente!";
            response.Data = new AuthResponseDto
            {
                Token = jwtToken,
                RefreshToken = refreshToken,
                User = userProfile
            };
            return response;
        }

        // Caso normal: nueva cuenta
        var desiredUsername = !string.IsNullOrWhiteSpace(request.Username) 
            ? request.Username.Trim().ToLowerInvariant() 
            : user.Username;

        var userWithSameUsername = await _unitOfWork.Users.GetByUsernameAsync(desiredUsername);
        if (userWithSameUsername != null && userWithSameUsername.Id != user.Id)
        {
            desiredUsername = normalizedEmail.Split('@')[0];
            var stillTaken = await _unitOfWork.Users.GetByUsernameAsync(desiredUsername);
            if (stillTaken != null && stillTaken.Id != user.Id)
            {
                desiredUsername = $"{desiredUsername}{new Random().Next(10, 99)}";
            }
        }

        user.Username = desiredUsername;
        user.Email = normalizedEmail;
        user.Password = _passwordHasher.Hash(request.Password);
        if (!string.IsNullOrWhiteSpace(request.DisplayName))
        {
            user.DisplayName = request.DisplayName.Trim();
        }
        user.Token = null; // Token consumido

        var updated = await _unitOfWork.Users.UpdateAsync(user);
        if (!updated)
        {
            response.isSuccess = false;
            response.Message = "Error al actualizar la cuenta en la base de datos.";
            return response;
        }
        await _unitOfWork.Save();

        var token = _jwtTokenGenerator.GenerateToken(user);
        var newRefreshToken = await CreateSessionAsync(user);

        var profile = _mapper.Map<UserProfileDto>(user);

        response.isSuccess = true;
        response.Message = "¡Cuenta activada exitosamente! Bienvenido a la quiniela.";
        response.Data = new AuthResponseDto
        {
            Token = token,
            RefreshToken = newRefreshToken,
            User = profile
        };

        return response;
    }

    public async Task<Response<UnclaimedQuinielaMembersDto>> GetUnclaimedMembersAsync(int? quinielaId = null)
    {
        var response = new Response<UnclaimedQuinielaMembersDto>();

        Quiniela? quiniela = null;
        if (quinielaId.HasValue && quinielaId.Value > 0)
        {
            quiniela = await _unitOfWork.Quinielas.GetAsync(quinielaId.Value);
        }
        else
        {
            var quinielas = (await _unitOfWork.Quinielas.GetAllAsync()).Where(q => q.Active && q.IsActive).ToList();
            quiniela = quinielas.OrderByDescending(q => q.Id).FirstOrDefault();
        }

        if (quiniela == null)
        {
            response.isSuccess = false;
            response.Message = "No se encontró una quiniela activa disponible.";
            return response;
        }

        var members = await _unitOfWork.QuinielaMembers.GetMembersAsync(quiniela.Id);
        bool needsSave = false;
        var unclaimedList = new List<UnclaimedMemberItemDto>();

        foreach (var m in members)
        {
            if (m.User == null) continue;
            bool isMigrated = m.User.Email.EndsWith("@quiniela.local", StringComparison.OrdinalIgnoreCase);
            if (!isMigrated) continue;

            if (string.IsNullOrWhiteSpace(m.User.Token))
            {
                m.User.Token = Guid.NewGuid().ToString("N");
                await _unitOfWork.Users.UpdateAsync(m.User);
                needsSave = true;
            }

            unclaimedList.Add(new UnclaimedMemberItemDto
            {
                MemberId = m.Id,
                UserId = m.UserId,
                Alias = m.Alias,
                TotalHits = m.TotalHits,
                TotalUpsets = m.TotalUpsets,
                CurrentStreak = m.CurrentStreak,
                ClaimToken = m.User.Token
            });
        }

        if (needsSave)
        {
            await _unitOfWork.Save();
        }

        response.isSuccess = true;
        response.Message = "Participantes pendientes de vinculación obtenidos con éxito.";
        response.Data = new UnclaimedQuinielaMembersDto
        {
            QuinielaId = quiniela.Id,
            QuinielaName = quiniela.Name,
            Members = unclaimedList.OrderBy(u => u.Alias).ToList()
        };

        return response;
    }

    public async Task<Response<AuthResponseDto>> LinkClaimedMemberForCurrentUserAsync(int currentUserId, string token)
    {
        var response = new Response<AuthResponseDto>();
        if (string.IsNullOrWhiteSpace(token))
        {
            response.isSuccess = false;
            response.Message = "Token de participante no proporcionado.";
            return response;
        }

        var tempUser = await _unitOfWork.Users.GetByTokenAsync(token.Trim());
        if (tempUser == null || !tempUser.Email.EndsWith("@quiniela.local", StringComparison.OrdinalIgnoreCase))
        {
            response.isSuccess = false;
            response.Message = "El participante seleccionado ya fue vinculado o el enlace es inválido.";
            return response;
        }

        var currentUser = await _unitOfWork.Users.GetAsync(currentUserId);
        if (currentUser == null || !currentUser.Active)
        {
            response.isSuccess = false;
            response.Message = "Usuario actual no encontrado o inactivo.";
            return response;
        }

        var tempMemberships = await _unitOfWork.QuinielaMembers.GetByUserIdAsync(tempUser.Id);
        foreach (var mem in tempMemberships)
        {
            var existingMembership = await _unitOfWork.QuinielaMembers.GetMembershipAsync(mem.QuinielaId, currentUser.Id);
            if (existingMembership == null)
            {
                var inactive = await _unitOfWork.QuinielaMembers.GetInactiveMembershipAsync(mem.QuinielaId, currentUser.Id);
                if (inactive != null)
                {
                    await ReactivateWithHistoryAsync(inactive, mem);
                    continue;
                }

                mem.UserId = currentUser.Id;
                mem.User = currentUser;
                await _unitOfWork.QuinielaMembers.UpdateAsync(mem);
            }
            else
            {
                if (existingMembership.TotalHits == 0 && mem.TotalHits > 0)
                {
                    existingMembership.TotalHits = mem.TotalHits;
                    existingMembership.TotalUpsets = mem.TotalUpsets;
                    existingMembership.TotalHumillaciones = mem.TotalHumillaciones;
                    existingMembership.CurrentStreak = mem.CurrentStreak;
                    existingMembership.BestStreak = mem.BestStreak;
                    existingMembership.Alias = mem.Alias;
                    await _unitOfWork.QuinielaMembers.UpdateAsync(existingMembership);
                }
                mem.Active = false;
                await _unitOfWork.QuinielaMembers.UpdateAsync(mem);
            }
        }

        tempUser.Active = false;
        tempUser.Token = null;
        await _unitOfWork.Users.UpdateAsync(tempUser);
        await _unitOfWork.Save();

        var jwtToken = _jwtTokenGenerator.GenerateToken(currentUser);
        var refreshToken = await CreateSessionAsync(currentUser);

        var profile = _mapper.Map<UserProfileDto>(currentUser);

        response.isSuccess = true;
        response.Message = "¡Historial de la quiniela vinculado exitosamente con tu cuenta!";
        response.Data = new AuthResponseDto
        {
            Token = jwtToken,
            RefreshToken = refreshToken,
            User = profile
        };

        return response;
    }

    /// <summary>
    /// SPEC-036 R14: el usuario ya tenía una fila dada de baja en esa quiniela y el índice único impide mover la temporal.
    /// Se reactiva la suya con los datos y el historial de la temporal, y la temporal se desactiva.
    /// </summary>
    private async Task ReactivateWithHistoryAsync(QuinielaMember inactive, QuinielaMember temporary)
    {
        inactive.Alias = temporary.Alias;
        inactive.Role = temporary.Role;
        inactive.PaidFee = temporary.PaidFee;
        inactive.JoinedAt = temporary.JoinedAt;
        inactive.TotalPoints = temporary.TotalPoints;
        inactive.TotalHits = temporary.TotalHits;
        inactive.TotalUpsets = temporary.TotalUpsets;
        inactive.TotalHumillaciones = temporary.TotalHumillaciones;
        inactive.CurrentStreak = temporary.CurrentStreak;
        inactive.BestStreak = temporary.BestStreak;
        inactive.Active = true;

        // Todo o nada: a medias, la persona quedaría duplicada y un reintento ya no entraría por aquí.
        await _unitOfWork.BeginTransactionAsync();
        try
        {
            await _unitOfWork.QuinielaMembers.UpdateAsync(inactive);
            await _unitOfWork.QuinielaMembers.TransferHistoryAsync(temporary.Id, inactive.Id);

            temporary.Active = false;
            await _unitOfWork.QuinielaMembers.UpdateAsync(temporary);
            await _unitOfWork.CommitTransactionAsync();
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync();
            throw;
        }
    }

    public async Task<Response<UserProfileDto>> UploadAvatarAsync(
        int userId,
        Stream fileStream,
        string fileName,
        string contentType,
        long fileLength,
        CancellationToken cancellationToken = default)
    {
        var response = new Response<UserProfileDto>();

        if (fileStream == null || fileLength <= 0)
        {
            response.isSuccess = false;
            response.Message = "Debe proporcionar una imagen válida.";
            return response;
        }

        // Límite de 5 MB (5,242,880 bytes)
        const long maxSizeBytes = 5 * 1024 * 1024;
        if (fileLength > maxSizeBytes)
        {
            response.isSuccess = false;
            response.Message = "El tamaño de la imagen no puede exceder los 5 MB.";
            return response;
        }

        var user = await _unitOfWork.Users.GetAsync(userId);
        if (user == null || !user.Active)
        {
            response.isSuccess = false;
            response.Message = "Usuario no encontrado.";
            return response;
        }

        if (_avatarStorageService == null)
        {
            response.isSuccess = false;
            response.Message = "El servicio de almacenamiento de imágenes no está disponible.";
            return response;
        }

        try
        {
            // Eliminar avatar anterior en disco si existe
            if (!string.IsNullOrWhiteSpace(user.AvatarUrl))
            {
                await _avatarStorageService.DeleteAvatarAsync(user.AvatarUrl, cancellationToken);
            }

            // Guardar nuevo avatar con validación de magic bytes y sanitización de ruta
            var avatarUrl = await _avatarStorageService.SaveAvatarAsync(
                userId,
                fileStream,
                fileName,
                contentType,
                cancellationToken);

            user.AvatarUrl = avatarUrl;
            user.LastModified = DateTime.UtcNow;

            await _unitOfWork.Users.UpdateAsync(user);
            await _unitOfWork.Save();

            response.isSuccess = true;
            response.Message = "Foto de perfil actualizada exitosamente.";
            response.Data = _mapper.Map<UserProfileDto>(user);
            return response;
        }
        catch (ArgumentException ex)
        {
            response.isSuccess = false;
            response.Message = ex.Message;
            return response;
        }
        catch (Exception ex)
        {
            response.isSuccess = false;
            response.Message = $"Error al procesar la foto de perfil: {ex.Message}";
            return response;
        }
    }

    public async Task<Response<UserProfileDto>> RemoveAvatarAsync(int userId, CancellationToken cancellationToken = default)
    {
        var response = new Response<UserProfileDto>();
        var user = await _unitOfWork.Users.GetAsync(userId);
        if (user == null || !user.Active)
        {
            response.isSuccess = false;
            response.Message = "Usuario no encontrado.";
            return response;
        }

        if (!string.IsNullOrWhiteSpace(user.AvatarUrl) && _avatarStorageService != null)
        {
            await _avatarStorageService.DeleteAvatarAsync(user.AvatarUrl, cancellationToken);
        }

        user.AvatarUrl = null;
        user.LastModified = DateTime.UtcNow;

        await _unitOfWork.Users.UpdateAsync(user);
        await _unitOfWork.Save();

        response.isSuccess = true;
        response.Message = "Foto de perfil eliminada correctamente.";
        response.Data = _mapper.Map<UserProfileDto>(user);
        return response;
    }

    /// <summary>Crea la sesion de un dispositivo y devuelve su refresh token. No toca las sesiones de otros dispositivos.</summary>
    private async Task<string> CreateSessionAsync(User user)
    {
        var now = DateTime.UtcNow;
        var refreshToken = _jwtTokenGenerator.GenerateRefreshToken();

        await _unitOfWork.UserSessions.InsertAsync(new UserSession
        {
            UserId = user.Id,
            RefreshToken = refreshToken,
            ExpiresAt = now.AddDays(RefreshTokenLifetimeDays),
            CreatedAt = now,
            LastUsedAt = now
        });
        await _unitOfWork.UserSessions.PruneAsync(user.Id, MaxSessionsPerUser, now);

        return refreshToken;
    }

    public async Task<Response<AuthResponseDto>> RefreshAsync(RefreshRequestDto request)
    {
        var response = new Response<AuthResponseDto>();

        Response<AuthResponseDto> Fail(string message)
        {
            response.isSuccess = false;
            response.Message = message;
            return response;
        }

        if (string.IsNullOrWhiteSpace(request.AccessToken) || string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            return Fail("Tokens no proporcionados.");
        }

        // El access token ya expiro, pero su firma debe ser nuestra: de el sale el usuario.
        var principal = _jwtTokenGenerator.GetPrincipalFromExpiredToken(request.AccessToken);
        if (principal == null)
        {
            return Fail("AccessToken inválido.");
        }

        var nameIdentifierClaim = principal.Claims.FirstOrDefault(c =>
            c.Type == System.Security.Claims.ClaimTypes.NameIdentifier || c.Type == "sub" || c.Type == "nameid"
            || c.Type == System.Security.Claims.ClaimTypes.Name || c.Type == "name");
        if (nameIdentifierClaim == null || !int.TryParse(nameIdentifierClaim.Value, out var userId))
        {
            return Fail("AccessToken no contiene identificador de usuario.");
        }

        var now = DateTime.UtcNow;
        var session = await _unitOfWork.UserSessions.GetByRefreshTokenAsync(request.RefreshToken);
        User? user;
        string newRefreshToken;

        if (session != null)
        {
            var isCurrent = session.RefreshToken == request.RefreshToken;
            // Otra ventana (p. ej. la abierta por una notificacion push) acaba de rotar el token con este mismo valor.
            var isWithinGrace = !isCurrent
                && session.PreviousRefreshToken == request.RefreshToken
                && session.PreviousRefreshTokenValidUntil > now;

            if (session.UserId != userId || session.ExpiresAt <= now || (!isCurrent && !isWithinGrace))
            {
                return Fail("RefreshToken inválido o expirado.");
            }

            user = await _unitOfWork.Users.GetAsync(userId);
            if (user == null || !user.Active)
            {
                return Fail("RefreshToken inválido o expirado.");
            }

            // Dentro de la gracia no se rota otra vez: se entrega el token vigente para que
            // ambas ventanas terminen con el mismo refresh token.
            if (!isWithinGrace)
            {
                session.PreviousRefreshToken = session.RefreshToken;
                session.PreviousRefreshTokenValidUntil = now.AddSeconds(RefreshGraceSeconds);
                session.RefreshToken = _jwtTokenGenerator.GenerateRefreshToken();
                session.ExpiresAt = now.AddDays(RefreshTokenLifetimeDays);
            }

            session.LastUsedAt = now;
            await _unitOfWork.UserSessions.UpdateAsync(session);
            await _unitOfWork.Save();
            newRefreshToken = session.RefreshToken;
        }
        else
        {
            // Sesiones emitidas antes de UserSessions: el refresh token vivia en la fila del usuario.
            user = await _unitOfWork.Users.GetAsync(userId);
            if (user == null || !user.Active
                || string.IsNullOrEmpty(user.RefreshToken)
                || user.RefreshToken != request.RefreshToken
                || user.RefreshTokenExpiryTime <= now)
            {
                return Fail("RefreshToken inválido o expirado.");
            }

            newRefreshToken = await CreateSessionAsync(user);
            user.RefreshToken = null;
            user.RefreshTokenExpiryTime = null;
            await _unitOfWork.Users.UpdateAsync(user);
            await _unitOfWork.Save();
        }

        response.isSuccess = true;
        response.Message = "Token renovado exitosamente.";
        response.Data = new AuthResponseDto
        {
            Token = _jwtTokenGenerator.GenerateToken(user),
            RefreshToken = newRefreshToken,
            User = _mapper.Map<UserProfileDto>(user)
        };

        return response;
    }
}
