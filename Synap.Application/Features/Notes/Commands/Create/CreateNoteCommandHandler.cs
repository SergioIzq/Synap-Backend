using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;
using Synap.Domain;
using Synap.Shared.Application;
using Synap.Shared.Application.BackgroundJobs;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Application.Features.Notes.Commands.Create;

public sealed class CreateNoteCommandHandler : ICommandHandler<CreateNoteCommand, Guid>
{
    public static readonly Error InvalidStatus = Error.Validation(
        $"El estado de la nota debe ser uno de: {string.Join(", ", NoteStatusWire.AcceptedValues)}.");

    private readonly INoteWriteRepository _noteWriteRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;
    private readonly IBackgroundJobQueue _backgroundJobQueue;
    private readonly ITagWriteRepository _tagWriteRepository;
    private readonly IAreaReadRepository? _areaReadRepository;

    public CreateNoteCommandHandler(
        INoteWriteRepository noteWriteRepository,
        ITagWriteRepository tagWriteRepository,
        IUnitOfWork unitOfWork,
        IUserContext userContext,
        IBackgroundJobQueue backgroundJobQueue)
        : this(noteWriteRepository, tagWriteRepository, unitOfWork, userContext, backgroundJobQueue, null)
    {
    }

    /// <summary>El que usa la inyección de dependencias: el de más parámetros.</summary>
    public CreateNoteCommandHandler(
        INoteWriteRepository noteWriteRepository,
        ITagWriteRepository tagWriteRepository,
        IUnitOfWork unitOfWork,
        IUserContext userContext,
        IBackgroundJobQueue backgroundJobQueue,
        IAreaReadRepository? areaReadRepository)
    {
        _noteWriteRepository = noteWriteRepository;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
        _backgroundJobQueue = backgroundJobQueue;
        _tagWriteRepository = tagWriteRepository;
        _areaReadRepository = areaReadRepository;
    }

    public async Task<Result<Guid>> Handle(CreateNoteCommand request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();

        // Validate everything before touching anything: a bad tag or a bad status rejects the
        // whole note, creating neither it nor any tag.
        if (!NoteStatusWire.TryParse(request.Status, out var status))
        {
            return Result.Failure<Guid>(InvalidStatus);
        }

        var tagNames = TagAssignment.Normalize(request.Tags);
        if (tagNames.IsFailure)
        {
            return Result.Failure<Guid>(tagNames.Error);
        }

        // Un elemento ajeno es uno que no existe (specs/knowledge-vault «Elemento ajeno»).
        AreaId? areaId = null;
        if (request.AreaId is { } requestedArea)
        {
            if (_areaReadRepository is null || await _areaReadRepository.LineageAsync(userId, requestedArea, cancellationToken) is null)
            {
                return Result.Failure<Guid>(Area.NotFound);
            }

            areaId = AreaId.CreateFromDatabase(requestedArea);
        }

        var tags = new List<Tag>();
        foreach (var name in tagNames.Value)
        {
            tags.Add(await TagAssignment.GetOrCreateAsync(_tagWriteRepository, userId, name, cancellationToken));
        }

        // Tags, note and note_tags are saved by the same SaveChanges - all or nothing.
        var note = await NoteCreationSupport.CreateAndPersistAsync(
            _noteWriteRepository,
            _unitOfWork,
            _backgroundJobQueue,
            userId,
            request.Type ?? NoteTypeInference.Infer(request.Content),
            string.IsNullOrWhiteSpace(request.Title) ? null : request.Title.Trim(),
            request.Content,
            cancellationToken,
            tags,
            status,
            areaId);

        return Result.Success(note.Id.Value);
    }
}
