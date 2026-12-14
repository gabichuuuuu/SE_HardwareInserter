using System;
using System.Collections.Generic;
using SE_HardwareInserter.Core.Diagnostics;
using SE_HardwareInserter.Core.Geometry;
using SE_HardwareInserter.Core.Localization;
using SolidEdgeAssembly;
using SolidEdgeFramework;
using SolidEdgeGeometry;

namespace SE_HardwareInserter.SolidEdge
{
    /// <summary>Resultado observable de intentar revertir una inserción provisional.</summary>
    public sealed class RollbackResult
    {
        internal RollbackResult(IReadOnlyList<Exception> diagnostics, bool occurrenceDeleted)
        {
            Diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
            OccurrenceDeleted = occurrenceDeleted;
        }

        /// <summary>True cuando la occurrence provisional ya no permanece en el ensamblaje.</summary>
        public bool OccurrenceDeleted { get; }

        /// <summary>True cuando el estado final quedó limpio, aunque hubiera advertencias intermedias.</summary>
        public bool CleanupComplete => OccurrenceDeleted;

        /// <summary>Alias de compatibilidad de <see cref="CleanupComplete"/>.</summary>
        public bool Succeeded => CleanupComplete;

        /// <summary>Fallos históricos de borrado observados durante la limpieza.</summary>
        public IReadOnlyList<Exception> Diagnostics { get; }

        /// <summary>Alias de compatibilidad de <see cref="Diagnostics"/>.</summary>
        public IReadOnlyList<Exception> Failures => Diagnostics;
    }

    /// <summary>Indica que una reversión solicitada explícitamente quedó incompleta.</summary>
    public sealed class InsertionRollbackException : Exception
    {
        internal InsertionRollbackException(RollbackResult result)
            : base(L10n.T(
                $"The temporary occurrence could not be removed ({result.Diagnostics.Count} cleanup diagnostic(s)).",
                $"La occurrence provisional no pudo eliminarse ({result.Diagnostics.Count} diagnóstico(s) de limpieza).",
                $"De tijdelijke occurrence kon niet worden verwijderd ({result.Diagnostics.Count} opruimdiagnose(s)).",
                $"Occurrence sementara tidak dapat dialih keluar ({result.Diagnostics.Count} diagnostik pembersihan)."))
        {
            Result = result;
        }

        public RollbackResult Result { get; }
    }

    /// <summary>Conserva el fallo operativo original cuando además falla parte del rollback.</summary>
    public sealed class InsertionOperationException : Exception
    {
        internal InsertionOperationException(Exception operationFailure, RollbackResult rollback)
            : base(
                L10n.T(
                    $"The insertion failed and the cleanup was left incomplete ({rollback.Failures.Count} failure(s)).",
                    $"La operación de inserción falló y la limpieza quedó incompleta ({rollback.Failures.Count} fallo(s)).",
                    $"Het invoegen is mislukt en het opruimen is onvolledig gebleven ({rollback.Failures.Count} fout(en)).",
                    $"Pemasukan gagal dan pembersihan tidak lengkap ({rollback.Failures.Count} kegagalan)."),
                operationFailure)
        {
            Rollback = rollback;
        }

        public RollbackResult Rollback { get; }
    }

    /// <summary>
    /// Inserción provisional de una occurrence. Si no se confirma mediante restricciones o
    /// <see cref="CommitFree"/>, <see cref="Dispose"/> elimina relaciones y occurrence.
    /// </summary>
    public sealed class InsertionSession : IDisposable
    {
        private readonly IScrewGeometryResolver _automaticResolver;
        private readonly IAppLogger _logger;
        private readonly string _operationId;
        private readonly string _assemblyFullName;
        private AssemblyDocument? _assembly;
        private Occurrences? _occurrences;
        private Occurrence? _occurrence;
        private Relations3d? _relations;
        private GroundRelation3d? _ground;
        private Reference? _screwAxisReference;
        private Reference? _screwSupportReference;
        private AxialRelation3d? _axial;
        private PlanarRelation3d? _planar;
        private bool _axialDeleted;
        private bool _planarDeleted;
        private bool _occurrenceDeleted;
        private bool _committed;
        private bool _failed;
        private bool _disposed;
        private readonly List<Exception> _rollbackFailures = new List<Exception>();

        internal InsertionSession(
            AssemblyDocument assembly,
            Occurrences occurrences,
            Occurrence occurrence,
            Relations3d relations,
            string assemblyFullName,
            IScrewGeometryResolver automaticResolver,
            IAppLogger logger,
            string operationId)
        {
            _assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
            _occurrences = occurrences ?? throw new ArgumentNullException(nameof(occurrences));
            _occurrence = occurrence ?? throw new ArgumentNullException(nameof(occurrence));
            _relations = relations ?? throw new ArgumentNullException(nameof(relations));
            _assemblyFullName = !string.IsNullOrWhiteSpace(assemblyFullName)
                ? assemblyFullName
                : throw new ArgumentException("La identidad del ensamblaje no puede estar vacía.", nameof(assemblyFullName));
            _automaticResolver = automaticResolver ?? throw new ArgumentNullException(nameof(automaticResolver));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _operationId = !string.IsNullOrWhiteSpace(operationId)
                ? operationId
                : throw new ArgumentException("El identificador de operación no puede estar vacío.", nameof(operationId));
            LogInfo("begin", "Occurrence provisional creada y mantenida grounded.");
        }

        /// <summary>Identificador estable usado por todas las fases diagnósticas de la inserción.</summary>
        public string OperationId => _operationId;

        /// <summary>Identidad del ensamblaje propietario de la occurrence provisional.</summary>
        public string AssemblyFullName => _assemblyFullName;

        /// <summary>Diagnóstico de la última resolución automática no resuelta.</summary>
        public string LastAutomaticResolutionMessage { get; private set; } = string.Empty;

        /// <summary>Fallos de limpieza observados, incluidos los registrados por <see cref="Dispose"/>.</summary>
        public IReadOnlyList<Exception> LastRollbackFailures => _rollbackFailures.ToArray();

        /// <summary>Diagnósticos históricos producidos durante uno o más intentos de rollback.</summary>
        public IReadOnlyList<Exception> LastRollbackDiagnostics => _rollbackFailures.ToArray();

        /// <summary>Indica si se encontró la relación Ground al confirmar la operación.</summary>
        public bool? GroundWasPresent { get; private set; }

        /// <summary>
        /// Intenta resolver y aplicar restricciones automáticamente. Los resultados ambiguos o no
        /// soportados no eliminan la relación Ground y permiten continuar con selección guiada.
        /// </summary>
        public AutomaticResolution TryApplyAutomaticConstraints(CapturedHoleGeometry hole)
        {
            EnsureReady();
            ValidateHole(hole);
            LogInfo("automatic", "Comienza la resolución automática de geometría.");

            using (var resolution = _automaticResolver.Resolve(Occurrence, hole.DiameterMm))
            {
                LastAutomaticResolutionMessage = resolution.Message;
                if (resolution.Status != AutomaticResolution.Resolved)
                {
                    LogInfo(
                        "automatic",
                        "La resolución automática requiere intervención del usuario.",
                        new Dictionary<string, string> { ["result"] = resolution.Status.ToString() });
                    return resolution.Status;
                }

                Reference? axisReference = null;
                Reference? supportReference = null;
                try
                {
                    axisReference = CreateOwnedReference(resolution.AxisFace);
                    Array? supportPoint = null;
                    if (hole.SupportReference != null)
                    {
                        supportReference = CreateOwnedReference(resolution.HeadBottomFace);
                        supportPoint = GeometryInterop.GetPointOnFace(resolution.HeadBottomFace);
                    }

                    ApplyOwnedConstraints(
                        hole,
                        ref axisReference,
                        ref supportReference,
                        supportPoint,
                        resolution.SeatOutwardNormal);
                    LogInfo("commit", "Inserción confirmada con restricciones automáticas.");
                    return AutomaticResolution.Resolved;
                }
                catch (Exception ex)
                {
                    var rollback = MarkFailedAndRollback();
                    LogRollbackResult("automatic", ex, rollback);
                    if (!rollback.Succeeded) throw new InsertionOperationException(ex, rollback);
                    throw;
                }
                finally
                {
                    ComInterop.ReleaseOwned(ref supportReference);
                    ComInterop.ReleaseOwned(ref axisReference);
                }
            }
        }

        /// <summary>
        /// Aplica restricciones con las caras del hardware elegidas a mano. Las caras son prestadas
        /// y pertenecen al archivo del hardware, así que sirven para cualquier occurrence suya.
        /// </summary>
        public void ApplyFaceConstraints(CapturedHoleGeometry hole, ManualScrewFaces faces)
        {
            EnsureReady();
            ValidateHole(hole);
            if (faces == null) throw new ArgumentNullException(nameof(faces));
            LogInfo("guided", "Comienza la aplicación de las caras elegidas a mano.");

            Reference? ownedAxis = null;
            Reference? ownedSupport = null;
            try
            {
                ownedAxis = CreateOwnedReference(faces.AxisFace);
                Array? supportPoint = null;
                GeometryVector3? seatNormal = null;
                if (hole.SupportReference != null)
                {
                    ownedSupport = CreateOwnedReference(faces.SupportFace);
                    supportPoint = GeometryInterop.GetPointOnFace(faces.SupportFace);
                    seatNormal = faces.SeatOutwardNormal;
                }

                ApplyOwnedConstraints(hole, ref ownedAxis, ref ownedSupport, supportPoint, seatNormal);
                LogInfo("commit", "Inserción confirmada con las caras elegidas a mano.");
            }
            catch (Exception ex)
            {
                var rollback = MarkFailedAndRollback();
                LogRollbackResult("guided", ex, rollback);
                if (!rollback.Succeeded) throw new InsertionOperationException(ex, rollback);
                throw;
            }
            finally
            {
                ComInterop.ReleaseOwned(ref ownedSupport);
                ComInterop.ReleaseOwned(ref ownedAxis);
            }
        }

        /// <summary>Confirma una inserción libre eliminando su relación Ground inicial.</summary>
        public void CommitFree()
        {
            EnsureReady();
            LogInfo("free", "Comienza la confirmación como inserción libre.");
            try
            {
                TryDeleteGroundRelation();
                _committed = true;
                LogInfo("commit", "Inserción libre confirmada.");
            }
            catch (Exception ex)
            {
                var rollback = MarkFailedAndRollback();
                LogRollbackResult("free", ex, rollback);
                if (!rollback.Succeeded) throw new InsertionOperationException(ex, rollback);
                throw;
            }
        }

        /// <summary>Revierte explícitamente la inserción o informa mediante excepción si queda incompleta.</summary>
        public RollbackResult Rollback()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(InsertionSession));
            if (_committed) throw new InvalidOperationException(L10n.T(
                "A committed insertion cannot be rolled back from this session.",
                "Una inserción confirmada no puede revertirse desde esta sesión.",
                "Een bevestigde invoeging kan vanuit deze sessie niet ongedaan worden gemaakt.",
                "Pemasukan yang telah disahkan tidak boleh dibatalkan daripada sesi ini."));
            LogInfo("rollback", "Comienza el rollback explícito.");
            _failed = true;
            var result = RollbackInternal();
            if (!result.Succeeded)
            {
                LogError("rollback-incomplete", "El rollback explícito quedó incompleto.");
                throw new InsertionRollbackException(result);
            }
            LogInfo("rollback", "Rollback completado.");
            return result;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (!_committed)
            {
                var rollback = RollbackInternal();
                if (rollback.Succeeded) LogInfo("rollback", "Rollback completado durante Dispose.");
                else LogError("rollback-incomplete", "El rollback durante Dispose quedó incompleto.");
            }
            ReleaseOwnedObjects();
        }

        private AssemblyDocument Assembly => _assembly
            ?? throw new ObjectDisposedException(nameof(InsertionSession));

        private Occurrence Occurrence => _occurrence
            ?? throw new ObjectDisposedException(nameof(InsertionSession));

        private Relations3d Relations => _relations
            ?? throw new ObjectDisposedException(nameof(InsertionSession));

        private void EnsureReady()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(InsertionSession));
            if (_committed) throw new InvalidOperationException(L10n.T(
                "The insertion was already committed.",
                "La inserción ya fue confirmada.",
                "De invoeging is al bevestigd.",
                "Pemasukan sudah disahkan."));
            if (_failed) throw new InvalidOperationException(L10n.T(
                "The insertion failed and a rollback was already attempted.",
                "La inserción falló y ya se intentó revertir.",
                "De invoeging is mislukt en er is al geprobeerd deze ongedaan te maken.",
                "Pemasukan gagal dan pembatalan sudah dicuba."));
        }

        private void ValidateHole(CapturedHoleGeometry hole)
        {
            if (hole == null) throw new ArgumentNullException(nameof(hole));
            if (!ComInterop.HasSameIdentity(hole.AssemblyDocumentIdentity, Assembly))
            {
                throw new InvalidOperationException(
                    L10n.T(
                        "The captured geometry belongs to another assembly. Capture the hole again.",
                        "La geometría capturada pertenece a otro ensamblaje. Vuelva a capturar el agujero.",
                        "De vastgelegde geometrie hoort bij een andere samenstelling. Leg het gat opnieuw vast.",
                        "Geometri yang ditangkap milik pemasangan lain. Tangkap lubang itu sekali lagi."));
            }
            if (!string.Equals(hole.AssemblyFullName, _assemblyFullName, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    L10n.T(
                        "The path of the assembly changed since the capture. Capture the hole again.",
                        "La identidad de ruta del ensamblaje cambió desde la captura. Vuelva a capturar el agujero.",
                        "Het pad van de samenstelling is gewijzigd sinds het vastleggen. Leg het gat opnieuw vast.",
                        "Laluan pemasangan telah berubah sejak tangkapan. Tangkap lubang itu sekali lagi."));
            }
        }

        /// <summary>Comprueba que la referencia pertenece a la occurrence provisional de esta sesión.</summary>
        internal void ValidateReferenceBelongsToOccurrence(Reference reference)
        {
            if (reference == null) throw new ArgumentNullException(nameof(reference));
            if (_disposed) throw new ObjectDisposedException(nameof(InsertionSession));
            object? topOccurrence = null;
            try
            {
                topOccurrence = ComInterop.GetOwnedTopOccurrence(reference);
                if (!ComInterop.HasSameIdentity(topOccurrence, Occurrence))
                {
                    throw new InvalidOperationException(
                        L10n.T(
                            "The selected face does not belong to the hardware just inserted.",
                            "La cara seleccionada no pertenece al hardware recién insertado.",
                            "Het geselecteerde vlak hoort niet bij de zojuist ingevoegde hardware.",
                            "Muka yang dipilih bukan milik perkakasan yang baru dimasukkan."));
                }
            }
            finally
            {
                ComInterop.ReleaseOwned(ref topOccurrence);
            }
        }

        private Reference CreateOwnedReference(Face face)
        {
            object? created = null;
            try
            {
                created = Assembly.CreateReference(Occurrence, face);
                if (!(created is Reference reference))
                {
                    throw new InvalidOperationException(L10n.T(
                        "Solid Edge did not return a valid assembly Reference.",
                        "Solid Edge no devolvió una Reference de ensamblaje válida.",
                        "Solid Edge gaf geen geldige Reference van de samenstelling terug.",
                        "Solid Edge tidak memulangkan Reference pemasangan yang sah."));
                }
                created = null;
                return reference;
            }
            finally
            {
                ComInterop.ReleaseOwned(ref created);
            }
        }

        private void ApplyOwnedConstraints(
            CapturedHoleGeometry hole,
            ref Reference? axisReference,
            ref Reference? supportReference,
            Array? screwSupportPoint,
            GeometryVector3? screwSeatNormal)
        {
            if (axisReference == null) throw new ArgumentNullException(nameof(axisReference));
            _screwAxisReference = axisReference;
            axisReference = null;
            _screwSupportReference = supportReference;
            supportReference = null;

            TryDeleteGroundRelation();

            var holeSupportReference = hole.SupportReference;
            if (holeSupportReference == null)
            {
                var axialFailure = AddAxialWithFlipRetry(hole);
                if (axialFailure != null) throw axialFailure;
                _axial!.FixedRotate = true;
                _committed = true;
                return;
            }

            if (_screwSupportReference == null || screwSupportPoint == null)
            {
                throw new InvalidOperationException(L10n.T(
                    "The support reference or support point of the hardware is missing.",
                    "Faltan la referencia o el punto de apoyo del hardware.",
                    "De steunreferentie of het steunpunt van de hardware ontbreekt.",
                    "Rujukan sokongan atau titik sokongan perkakasan tiada."));
            }
            var holeSupportPoint = hole.SupportPoint
                ?? throw new InvalidOperationException(L10n.T(
                    "The capture does not keep the support point.",
                    "La captura no conserva el punto de apoyo.",
                    "Het vastleggen bewaart het steunpunt niet.",
                    "Tangkapan tidak menyimpan titik sokongan."));

            // El plano se aplica primero porque es el que fija el sentido del tornillo. En SE 2026
            // NormalsAligned=true es el que deja la cabeza contra el apoyo con estas caras; como el
            // sentido depende de cómo estén parametrizadas, decide la comprobación posterior del
            // asiento y el otro valor queda de reserva.
            InvalidOperationException? failure = null;
            foreach (var normalsAligned in new[] { true, false })
            {
                failure = TryConstrain(
                    hole,
                    holeSupportReference,
                    screwSupportPoint,
                    holeSupportPoint,
                    normalsAligned,
                    screwSeatNormal);
                if (failure == null)
                {
                    _axial!.FixedRotate = true;
                    _committed = true;
                    return;
                }
                DeleteOwnedRelations();
            }
            throw failure!;
        }

        private InvalidOperationException? TryConstrain(
            CapturedHoleGeometry hole,
            Reference holeSupportReference,
            Array screwSupportPoint,
            Array holeSupportPoint,
            bool normalsAligned,
            GeometryVector3? screwSeatNormal)
        {
            var screwPoint = (Array)screwSupportPoint.Clone();
            var holePoint = (Array)holeSupportPoint.Clone();
            _planar = Relations.AddPlanar(
                _screwSupportReference,
                holeSupportReference,
                NormalsAligned: normalsAligned,
                ref screwPoint,
                ref holePoint);
            _planarDeleted = false;
            if (!IsSolved(_planar))
            {
                return CreateUnsolvedException("planar", _planar.Status, _planar.DetailedStatus);
            }

            var axialFailure = AddAxialWithFlipRetry(hole);
            if (axialFailure != null) return axialFailure;
            if (!IsSolved(_planar))
            {
                return CreateUnsolvedException("planar", _planar.Status, _planar.DetailedStatus);
            }
            return CheckSeatOrientation(hole, screwSeatNormal);
        }

        private InvalidOperationException? AddAxialWithFlipRetry(CapturedHoleGeometry hole)
        {
            _axial = Relations.AddAxial(
                _screwAxisReference,
                hole.AxisReference,
                NormalsAligned: false);
            _axialDeleted = false;
            if (!IsSolved(_axial))
            {
                _axial.Flip();
            }
            return IsSolved(_axial)
                ? null
                : CreateUnsolvedException("axial", _axial.Status, _axial.DetailedStatus);
        }

        /// <summary>
        /// Comprueba, con la posición ya resuelta, que el asiento del hardware mira contra la cara
        /// de apoyo del agujero. Devuelve null solo si se comprobó y es correcto: una posición que
        /// no puede comprobarse no se conserva, porque la cabeza podría quedar enterrada.
        /// </summary>
        private InvalidOperationException? CheckSeatOrientation(
            CapturedHoleGeometry hole,
            GeometryVector3? screwSeatNormal)
        {
            var holeNormal = hole.SupportOutwardNormal;
            if (!holeNormal.HasValue || !screwSeatNormal.HasValue)
            {
                return CreateUncheckedOrientationException();
            }
            if (!FaceGeometryReader.TryReadMatrix(Occurrence, out var matrix))
            {
                return CreateUncheckedOrientationException();
            }

            var seat = FaceGeometryReader.TransformDirection(matrix, screwSeatNormal.Value);
            if (!seat.IsFinite || seat.Length <= 1e-9) return CreateUncheckedOrientationException();

            var alignment = GeometryVector3.Dot(seat.Normalize(), holeNormal.Value);
            LogInfo(
                "orientation",
                "Sentido del asiento respecto a la cara de apoyo.",
                new Dictionary<string, string>
                {
                    ["dot"] = alignment.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture),
                });
            return alignment <= -0.99
                ? null
                : new InvalidOperationException(
                    L10n.T(
                        "The hardware ended up with its head inside the hole; that position is not kept.",
                        "El hardware quedó con la cabeza hacia dentro del agujero; no se conserva esa posición.",
                        "De kop van de hardware is in het gat terechtgekomen; die positie wordt niet behouden.",
                        "Kepala perkakasan berada di dalam lubang; kedudukan itu tidak dikekalkan."));
        }

        private static InvalidOperationException CreateUncheckedOrientationException() =>
            new InvalidOperationException(
                L10n.T(
                    "It could not be checked which way the head of the hardware faces; that position is not kept.",
                    "No se pudo comprobar hacia dónde queda la cabeza del hardware; no se conserva esa posición.",
                    "Er kon niet worden gecontroleerd welke kant de kop van de hardware op wijst; die positie wordt niet behouden.",
                    "Arah kepala perkakasan tidak dapat disemak; kedudukan itu tidak dikekalkan."));

        private void DeleteOwnedRelations()
        {
            if (_axial != null && !_axialDeleted) _axial.Delete();
            ComInterop.ReleaseOwned(ref _axial);
            _axialDeleted = false;

            if (_planar != null && !_planarDeleted) _planar.Delete();
            ComInterop.ReleaseOwned(ref _planar);
            _planarDeleted = false;
        }

        private bool TryDeleteGroundRelation()
        {
            object? occurrenceRelationsObject = null;
            Relations3d? occurrenceRelations = null;
            object? relationObject = null;
            try
            {
                occurrenceRelationsObject = Occurrence.Relations3d;
                occurrenceRelations = occurrenceRelationsObject as Relations3d
                    ?? throw new InvalidOperationException(L10n.T(
                        "Solid Edge did not return the relationships of the occurrence.",
                        "Solid Edge no devolvió las relaciones de la occurrence.",
                        "Solid Edge gaf de relaties van de occurrence niet terug.",
                        "Solid Edge tidak memulangkan hubungan occurrence itu."));
                occurrenceRelationsObject = null;

                for (var index = 1; index <= occurrenceRelations.Count; index++)
                {
                    relationObject = occurrenceRelations.Item(index);
                    if (relationObject is GroundRelation3d ground)
                    {
                        _ground = ground;
                        relationObject = null;
                        break;
                    }
                    ComInterop.ReleaseOwned(ref relationObject);
                }

                if (_ground == null)
                {
                    GroundWasPresent = false;
                    return false;
                }
                GroundWasPresent = true;
                _ground.Delete();
                return true;
            }
            finally
            {
                ComInterop.ReleaseOwned(ref relationObject);
                ComInterop.ReleaseOwned(ref occurrenceRelations);
                ComInterop.ReleaseOwned(ref occurrenceRelationsObject);
            }
        }

        private static bool IsSolved(AxialRelation3d relation) =>
            relation.Status == Relation3dStatusConstants.igRelation3dStatusSolved &&
            relation.DetailedStatus == Relation3dDetailedStatusConstants.igRelation3dDetailedStatusSolved;

        private static bool IsSolved(PlanarRelation3d relation) =>
            relation.Status == Relation3dStatusConstants.igRelation3dStatusSolved &&
            relation.DetailedStatus == Relation3dDetailedStatusConstants.igRelation3dDetailedStatusSolved;

        private static InvalidOperationException CreateUnsolvedException(
            string relationName,
            Relation3dStatusConstants status,
            Relation3dDetailedStatusConstants detailedStatus) =>
            new InvalidOperationException(L10n.T(
                $"The {relationName} relationship was not solved (Status={status}, DetailedStatus={detailedStatus}).",
                $"La relación {relationName} no quedó resuelta (Status={status}, DetailedStatus={detailedStatus}).",
                $"De relatie {relationName} is niet opgelost (Status={status}, DetailedStatus={detailedStatus}).",
                $"Hubungan {relationName} tidak diselesaikan (Status={status}, DetailedStatus={detailedStatus})."));

        private RollbackResult MarkFailedAndRollback()
        {
            _failed = true;
            return RollbackInternal();
        }

        private RollbackResult RollbackInternal()
        {
            if (_occurrenceDeleted)
            {
                return new RollbackResult(Array.Empty<Exception>(), occurrenceDeleted: true);
            }

            var failures = new List<Exception>();
            if (!_planarDeleted && _planar != null)
            {
                try
                {
                    _planar.Delete();
                    _planarDeleted = true;
                }
                catch (Exception ex)
                {
                    failures.Add(new InvalidOperationException(L10n.T(
                        "The planar relationship could not be deleted.",
                        "No se pudo eliminar la relación planar.",
                        "De vlakke relatie kon niet worden verwijderd.",
                        "Hubungan satah tidak dapat dipadam."), ex));
                }
            }
            if (!_axialDeleted && _axial != null)
            {
                try
                {
                    _axial.Delete();
                    _axialDeleted = true;
                }
                catch (Exception ex)
                {
                    failures.Add(new InvalidOperationException(L10n.T(
                        "The axial relationship could not be deleted.",
                        "No se pudo eliminar la relación axial.",
                        "De axiale relatie kon niet worden verwijderd.",
                        "Hubungan paksi tidak dapat dipadam."), ex));
                }
            }
            if (!_occurrenceDeleted && _occurrence != null)
            {
                try
                {
                    _occurrence.Delete();
                    _occurrenceDeleted = true;
                }
                catch (Exception ex)
                {
                    failures.Add(new InvalidOperationException(L10n.T(
                        "The temporary occurrence could not be deleted.",
                        "No se pudo eliminar la occurrence provisional.",
                        "De tijdelijke occurrence kon niet worden verwijderd.",
                        "Occurrence sementara tidak dapat dipadam."), ex));
                }
            }
            _rollbackFailures.AddRange(failures);
            return new RollbackResult(failures.ToArray(), _occurrenceDeleted);
        }

        private void LogRollbackResult(string phase, Exception exception, RollbackResult rollback)
        {
            if (rollback.Succeeded)
            {
                LogError(phase, "La operación falló y el rollback se completó.", exception);
            }
            else
            {
                LogError("rollback-incomplete", "La operación falló y el rollback quedó incompleto.", exception);
            }
        }

        private void LogInfo(
            string phase,
            string message,
            IReadOnlyDictionary<string, string>? context = null)
        {
            try
            {
                _logger.Info(_operationId, phase, message, context: context);
            }
            catch (Exception)
            {
                // Un logger inyectado no puede alterar la transacción COM.
            }
        }

        private void LogError(
            string phase,
            string message,
            Exception? exception = null,
            IReadOnlyDictionary<string, string>? context = null)
        {
            try
            {
                _logger.Error(_operationId, phase, message, exception, context);
            }
            catch (Exception)
            {
                // Un logger inyectado no puede alterar la transacción COM.
            }
        }

        private void ReleaseOwnedObjects()
        {
            ComInterop.ReleaseOwned(ref _planar);
            ComInterop.ReleaseOwned(ref _axial);
            ComInterop.ReleaseOwned(ref _ground);
            ComInterop.ReleaseOwned(ref _screwSupportReference);
            ComInterop.ReleaseOwned(ref _screwAxisReference);
            ComInterop.ReleaseOwned(ref _relations);
            ComInterop.ReleaseOwned(ref _occurrence);
            ComInterop.ReleaseOwned(ref _occurrences);
            ComInterop.ReleaseOwned(ref _assembly);
        }
    }
}
