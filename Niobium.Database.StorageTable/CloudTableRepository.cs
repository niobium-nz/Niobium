using Azure;
using Azure.Data.Tables;
using Microsoft.Extensions.Logging;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Niobium.Database.StorageTable
{
    public partial class CloudTableRepository<T>(IAzureTableClientFactory clientFactory, ILogger<CloudTableRepository<T>> logger) : IRepository<T> where T : class, new()
    {
        protected const string Equal = "eq";
        private static readonly List<T> emptyList = [];
        private static readonly List<string> minimumSelects = [nameof(ITableEntity.PartitionKey), nameof(ITableEntity.RowKey)];
        private static readonly EntityBag<T> emptyResult = new(emptyList, null);
        private readonly ILogger logger = logger;
        // Actual client provenance, not just a factory configuration flag. A derived repository
        // may override GetTableAsync and substitute a client with unknown replay behavior.
        private readonly ConditionalWeakTable<TableClient, SingleAttemptClient> singleAttemptClients = new();
        private sealed class SingleAttemptClient { }

        public string? TableName { get; set; }

        public async Task<bool> ExistsAsync(string partitionKey, string rowKey, CancellationToken cancellationToken = default)
        {
            if (clientFactory.ReportSemanticFailures)
                return await ReadSemanticPointAsync(partitionKey, rowKey, minimumSelects, entity => entity != null, cancellationToken);

            try
            {
                TableClient table = await GetTableAsync(DatabasePermissions.Query, partitionKey, cancellationToken);
                NullableResponse<EntityDictionary> response = await table.GetEntityIfExistsAsync<EntityDictionary>(partitionKey, rowKey, select: minimumSelects, cancellationToken: cancellationToken);
                return response.HasValue;
            }
            catch (RequestFailedException e)
            {
                string errorMessage = $"An Error occurred with status code {e.Status} while retrieving entity {partitionKey} -> {rowKey}: {e.Message}";
                logger?.LogWarning(errorMessage);
                throw new HttpRequestException(errorMessage, inner: e, statusCode: (HttpStatusCode)e.Status);
            }
        }

        public async Task<T?> RetrieveAsync(string partitionKey, string rowKey, IList<string>? fields = null, CancellationToken cancellationToken = default)
        {
            if (clientFactory.ReportSemanticFailures)
                return await ReadSemanticPointAsync(partitionKey, rowKey, fields, entity => entity?.FromTableEntity<T>(), cancellationToken);

            try
            {
                TableClient table = await GetTableAsync(DatabasePermissions.Query, partitionKey, cancellationToken);
                NullableResponse<EntityDictionary> response = await table.GetEntityIfExistsAsync<EntityDictionary>(partitionKey, rowKey, select: fields, cancellationToken: cancellationToken);

                return response.HasValue ? response.Value!.FromTableEntity<T>() : default;
            }
            catch (RequestFailedException e)
            {
                string errorMessage = $"An Error occurred with status code {e.Status} while retrieving entity {partitionKey} -> {rowKey}: {e.Message}";
                logger?.LogWarning(errorMessage);
                throw new HttpRequestException(errorMessage, inner: e, statusCode: (HttpStatusCode)e.Status);
            }
        }

        private async Task<TResult> ReadSemanticPointAsync<TResult>(string partitionKey, string rowKey,
            IList<string>? fields, Func<EntityDictionary?, TResult> project, CancellationToken cancellationToken)
        {
            try
            {
                // Only a provider response to this exact point operation may establish entity
                // absence. A missing dependency during client acquisition is not an empty row.
                TableClient table = await GetTableAsync(DatabasePermissions.Query, partitionKey, cancellationToken);
                EntityDictionary? entity;
                try
                {
                    Response<EntityDictionary> response = await table.GetEntityAsync<EntityDictionary>(
                        partitionKey, rowKey, select: fields, cancellationToken: cancellationToken);
                    if (response.GetRawResponse().IsError)
                        throw new RequestFailedException(response.GetRawResponse());
                    if (response.GetRawResponse().Status != 200)
                        throw new InvalidOperationException("Point retrieval returned an unexpected success status.");
                    using JsonDocument receipt = ParseSuccessfulPointResponse(response.GetRawResponse(), entityResponse: true);
                    entity = response.Value ?? throw new InvalidOperationException("Point retrieval returned no entity.");
                    ValidatePointResult(entity, partitionKey, rowKey, fields);
                }
                catch (RequestFailedException error) when (error.Status == 404 && error.ErrorCode == "EntityNotFound")
                {
                    entity = null;
                }
                catch (RequestFailedException error) when (error.Status == 404 && error.ErrorCode == "ResourceNotFound")
                {
                    // Azure Table's common ResourceNotFound is not entity-specific; Azurite
                    // also uses it for an absent row. Confirm with the same partition-scoped
                    // client and an exact-key query, not a table-existence permission or probe.
                    entity = await ConfirmPointByQueryAsync(table, partitionKey, rowKey, fields, cancellationToken);
                }

                return project(entity);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                throw StorageTableFailure.PointRead(error);
            }
        }

        private static async Task<EntityDictionary?> ConfirmPointByQueryAsync(TableClient table,
            string partitionKey, string rowKey, IList<string>? fields, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string filter = TableClient.CreateQueryFilter($"PartitionKey eq {partitionKey} and RowKey eq {rowKey}");
            AsyncPageable<EntityDictionary> query = table.QueryAsync<EntityDictionary>(
                filter: filter, maxPerPage: 2, select: fields, cancellationToken: cancellationToken);
            await using IAsyncEnumerator<Page<EntityDictionary>> pages =
                query.AsPages().GetAsyncEnumerator(cancellationToken);
            bool received = await pages.MoveNextAsync();
            if (!received)
                throw new InvalidOperationException("Exact-key query returned no page.");

            Page<EntityDictionary> page = pages.Current;
            if (page.GetRawResponse().IsError)
                throw new RequestFailedException(page.GetRawResponse());
            if (page.GetRawResponse().Status != 200 || page.ContinuationToken != null || page.Values.Count > 1)
                throw new InvalidOperationException("Exact-key query did not establish a complete unique result.");
            // The pinned SDK normalizes missing/null value arrays to empty. A
            // successful status alone cannot turn a malformed receipt into absence.
            ValidateExactQueryResponse(page);
            if (page.Values.Count == 0)
                return null;

            EntityDictionary entity = page.Values[0] ?? throw new InvalidOperationException("Exact-key query returned an empty entity.");
            ValidatePointResult(entity, partitionKey, rowKey, fields);
            return entity;
        }

        private static void ValidateExactQueryResponse(Page<EntityDictionary> page)
        {
            using JsonDocument document = ParseSuccessfulPointResponse(page.GetRawResponse(), entityResponse: false);
            int arrays = 0;
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                if (!String.Equals(property.Name, "value", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!property.NameEquals("value") || ++arrays != 1
                    || property.Value.ValueKind != JsonValueKind.Array
                    || property.Value.GetArrayLength() != page.Values.Count)
                    throw new InvalidOperationException("Exact-key query returned a malformed collection.");
            }
            if (arrays != 1)
                throw new InvalidOperationException("Exact-key query omitted its result collection.");
        }

        private static JsonDocument ParseSuccessfulPointResponse(Response response, bool entityResponse)
        {
            // A positive status with an explicit provider error is contradictory,
            // not evidence of presence or absence. Never surface the raw receipt.
            if (response.Headers.TryGetValue("x-ms-error-code", out _))
                throw new InvalidOperationException("Point read returned contradictory provider error metadata.");
            JsonDocument document = JsonDocument.Parse(response.Content.ToMemory());
            try
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                    throw new InvalidOperationException("Point read returned a malformed response.");
                foreach (JsonProperty property in document.RootElement.EnumerateObject())
                {
                    // An ordinary entity can legitimately have a scalar custom
                    // property named Error. OData error envelopes are not entities.
                    if (String.Equals(property.Name, "odata.error", StringComparison.OrdinalIgnoreCase)
                        || String.Equals(property.Name, "@odata.error", StringComparison.OrdinalIgnoreCase)
                        || (String.Equals(property.Name, "error", StringComparison.OrdinalIgnoreCase)
                            && (!entityResponse || property.Value.ValueKind == JsonValueKind.Object)))
                        throw new InvalidOperationException("Point read returned contradictory provider error metadata.");
                }
                return document;
            }
            catch
            {
                document.Dispose();
                throw;
            }
        }

        private static void ValidatePointResult(EntityDictionary entity, string partitionKey, string rowKey,
            IList<string>? fields)
        {
            // A selected projection may omit keys. Every returned key must be
            // exact, and a requested key must not silently disappear.
            foreach ((string field, string expected) in new[]
            {
                (nameof(ITableEntity.PartitionKey), partitionKey),
                (nameof(ITableEntity.RowKey), rowKey)
            })
            {
                if (entity.TryGetValue(field, out object? actual))
                {
                    if (actual is not string key || key != expected)
                        throw new InvalidOperationException("Point read returned a different entity.");
                }
                else if (fields == null || fields.Count == 0 || fields.Contains(field, StringComparer.Ordinal))
                {
                    throw new InvalidOperationException("Point read omitted a requested entity key.");
                }
            }
        }

        public Task<IEnumerable<T>> CreateAsync(IEnumerable<T> entities, bool replaceIfExist = false, DateTimeOffset? expiry = null, CancellationToken cancellationToken = default)
            => RunWriteAsync(state => CreateCoreAsync(entities, replaceIfExist, expiry, state, cancellationToken));

        private async Task<IEnumerable<T>> CreateCoreAsync(IEnumerable<T> entities, bool replaceIfExist, DateTimeOffset? expiry,
            WriteProgress? state, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(entities);
            if (!entities.Any())
            {
                return entities;
            }

            if (expiry.HasValue)
            {
                throw new NotSupportedException($"Setting of '{nameof(expiry)}' is not supported on Azure Storage Table.");
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            List<EntityDictionary> tableEntities = [];
            foreach (T entity in entities)
            {
                if (entity is ITrackable trackable && !trackable.Created.HasValue)
                {
                    trackable.Created = now;
                }

                tableEntities.Add(DBEntityHelper.ToTableEntity(entity));
            }

            TableClient table = await GetTableAsync(DatabasePermissions.Add, cancellationToken: cancellationToken);
            IEnumerable<EntityDictionary> result = replaceIfExist
                ? await ExecuteWriteAsync(state, table, DatabasePermissions.Add,
                    tableEntities,
                    async (entity, token) => await table.UpsertEntityAsync(entity, cancellationToken: cancellationToken),
                    entity => new TableTransactionAction(TableTransactionActionType.UpsertReplace, entity),
                    cancellationToken: cancellationToken)
                : await ExecuteWriteAsync(state, table, DatabasePermissions.Add,
                    tableEntities,
                    async (entity, token) => await table.AddEntityAsync(entity, cancellationToken: cancellationToken),
                    entity => new TableTransactionAction(TableTransactionActionType.Add, entity),
                    cancellationToken: cancellationToken);
            return state == null ? result.Select(r => r.FromTableEntity<T>()) : [.. result.Select(r => r.FromTableEntity<T>())];
        }

        public Task<IEnumerable<T>> UpdateAsync(IEnumerable<T> entities, bool preconditionCheck = true, bool mergeIfExists = false, CancellationToken cancellationToken = default)
            => RunWriteAsync(state => UpdateCoreAsync(entities, preconditionCheck, mergeIfExists, state, cancellationToken));

        private async Task<IEnumerable<T>> UpdateCoreAsync(IEnumerable<T> entities, bool preconditionCheck, bool mergeIfExists,
            WriteProgress? state, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(entities);

            if (!entities.Any())
            {
                return entities;
            }

            IEnumerable<EntityDictionary> tableEntities = ToTableEntities(entities, preconditionCheck);
            TableClient table = await GetTableAsync(DatabasePermissions.Update, cancellationToken: cancellationToken);

            IEnumerable<EntityDictionary> result = await ExecuteWriteAsync(state, table, DatabasePermissions.Update,
                tableEntities,
                async (entity, token) =>
                {
                    return await table.UpdateEntityAsync(
                        entity,
                        ifMatch: entity.ETag,
                        mode: mergeIfExists ? TableUpdateMode.Merge : TableUpdateMode.Replace,
                        cancellationToken: cancellationToken);
                },
                entity =>
                {
                    return new TableTransactionAction(
                        mergeIfExists ? TableTransactionActionType.UpdateMerge : TableTransactionActionType.UpdateReplace,
                        entity,
                        etag: entity.ETag);
                },
                cancellationToken: cancellationToken);
            return state == null ? result.Select(r => r.FromTableEntity<T>()) : [.. result.Select(r => r.FromTableEntity<T>())];
        }

        public Task DeleteAsync(IEnumerable<T> entities, bool preconditionCheck = true, bool successIfNotExist = true, CancellationToken cancellationToken = default)
            => RunWriteAsync(async state =>
            {
                await DeleteCoreAsync(entities, preconditionCheck, successIfNotExist, state, cancellationToken);
                return true;
            });

        private async Task DeleteCoreAsync(IEnumerable<T> entities, bool preconditionCheck, bool successIfNotExist,
            WriteProgress? state, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(entities);

            if (!entities.Any())
            {
                return;
            }

            IEnumerable<EntityDictionary> tableEntities = ToTableEntities(entities, preconditionCheck);
            TableClient table = await GetTableAsync(DatabasePermissions.Delete, cancellationToken: cancellationToken);

            await ExecuteWriteAsync(state, table, DatabasePermissions.Delete,
                tableEntities,
                async (entity, token) => await table.DeleteEntityAsync(
                    entity.PartitionKey,
                    entity.RowKey,
                    ifMatch: entity.ETag,
                    cancellationToken: cancellationToken),
                entity => new TableTransactionAction(
                    TableTransactionActionType.Delete,
                    entity,
                    etag: entity.ETag),
                errorSuppressed: successIfNotExist ? new[] { HttpStatusCode.NotFound } : null,
                cancellationToken: cancellationToken);
        }

        public async Task<EntityBag<T>> GetAsync(int limit, string? continuationToken = null, IList<string>? fields = null, CancellationToken cancellationToken = default)
        {
            return await QueryAsync(null, fields: fields, limit: limit, continuationToken: continuationToken, cancellationToken: cancellationToken);
        }

        public async Task<EntityBag<T>> GetAsync(string partitionKey, int limit, string? continuationToken = null, IList<string>? fields = null, CancellationToken cancellationToken = default)
        {
            return await QueryAsync(filter: $"{nameof(ITableEntity.PartitionKey)} {Equal} '{partitionKey}'", limit: limit, fields: fields, continuationToken: continuationToken, cancellationToken: cancellationToken);
        }

        public IAsyncEnumerable<T> GetAsync(IList<string>? fields = null, CancellationToken cancellationToken = default)
        {
            return QueryAsync(null, fields: fields, cancellationToken: cancellationToken);
        }

        public IAsyncEnumerable<T> GetAsync(string partitionKey, IList<string>? fields = null, CancellationToken cancellationToken = default)
        {
            return QueryAsync(filter: $"{nameof(ITableEntity.PartitionKey)} {Equal} '{partitionKey}'", fields: fields, cancellationToken: cancellationToken);
        }

        protected virtual async Task<EntityBag<T>> QueryAsync(string? filter, int limit, IList<string>? fields = null, string? continuationToken = null, CancellationToken cancellationToken = default)
        {
            try
            {
                return await QueryPageCoreAsync(filter, limit, fields, continuationToken, cancellationToken);
            }
            catch (Exception e) when (clientFactory.ReportSemanticFailures && e is not OperationCanceledException)
            {
                throw StorageTableFailure.Read(e);
            }
        }

        private async Task<EntityBag<T>> QueryPageCoreAsync(string? filter, int limit, IList<string>? fields, string? continuationToken, CancellationToken cancellationToken)
        {
            int? maxPerPage = FigureMaxQueryPageSize(limit);
            string? partition = ParsePartitionKey(filter);
            TableClient table = await GetTableAsync(DatabasePermissions.Query, partition, cancellationToken: cancellationToken);
            IAsyncEnumerable<Page<EntityDictionary>> pages = table.QueryAsync<EntityDictionary>(
                    filter: filter,
                    maxPerPage: maxPerPage,
                    select: fields,
                    cancellationToken: cancellationToken)
                .AsPages(continuationToken: continuationToken, pageSizeHint: maxPerPage);

            await using IAsyncEnumerator<Page<EntityDictionary>> enumerator = pages.GetAsyncEnumerator(cancellationToken);
            Page<EntityDictionary>? firstPage = await enumerator.MoveNextAsync() ? enumerator.Current : default;
            if (firstPage == null || firstPage.Values.Count == 0)
            {
                return emptyResult;
            }

            List<T> result = [.. firstPage.Values.Select(r => r.FromTableEntity<T>())];
            return new EntityBag<T>(result, firstPage.ContinuationToken);
        }

        protected virtual async IAsyncEnumerable<T> QueryAsync(string? filter, IList<string>? fields = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await using IAsyncEnumerator<T> enumerator = QueryStreamCoreAsync(filter, fields, cancellationToken).GetAsyncEnumerator(cancellationToken);
            while (true)
            {
                bool more;
                T item;
                try
                {
                    more = await enumerator.MoveNextAsync();
                    if (!more)
                        break;
                    item = enumerator.Current;
                }
                catch (Exception e) when (clientFactory.ReportSemanticFailures && e is not OperationCanceledException)
                {
                    throw StorageTableFailure.Read(e);
                }
                yield return item;
            }
        }

        private async IAsyncEnumerable<T> QueryStreamCoreAsync(string? filter, IList<string>? fields, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            string? partition = ParsePartitionKey(filter);
            TableClient table = await GetTableAsync(DatabasePermissions.Query, partition, cancellationToken: cancellationToken);
            AsyncPageable<EntityDictionary> result = table.QueryAsync<EntityDictionary>(
                filter: filter,
                select: fields,
                cancellationToken: cancellationToken);
            await foreach (EntityDictionary item in result.WithCancellation(cancellationToken))
            {
                if (item != null)
                {
                    T resultItem = item.FromTableEntity<T>();
                    if (resultItem != null)
                    {
                        yield return resultItem;
                    }
                }
            }
        }

        // This state is local to a single logical write, never the repository or a shared client.
        private sealed class WriteProgress
        {
            public bool Submitted { get; set; }
            public bool PreviousWriteConfirmed { get; set; }
            public bool SingleAttemptProven { get; set; }
        }

        private async Task<TResult> RunWriteAsync<TResult>(Func<WriteProgress?, Task<TResult>> action)
        {
            if (!clientFactory.ReportSemanticFailures)
                return await action(null);
            WriteProgress state = new();
            try
            {
                return await action(state);
            }
            catch (Exception e)
            {
                throw StorageTableFailure.Write(e, state.PreviousWriteConfirmed, state.Submitted,
                    state.SingleAttemptProven);
            }
        }

        private async Task<IEnumerable<TEntity>> ExecuteWriteAsync<TEntity>(WriteProgress? state,
            TableClient table, DatabasePermissions permission, IEnumerable<TEntity> entities,
            Func<TEntity, CancellationToken, Task<Response>> singleOperation,
            Func<TEntity, TableTransactionAction> batchOperation,
            IEnumerable<HttpStatusCode>? errorSuppressed = null,
            CancellationToken cancellationToken = default) where TEntity : ITableEntity
        {
            if (state == null)
                return await ExecuteBatchWithRetryAsync(permission, entities, singleOperation, batchOperation,
                    errorSuppressed, cancellationToken);

            state.SingleAttemptProven = singleAttemptClients.TryGetValue(table, out _);
            List<TEntity> values = [.. entities];
            // A multi-entity atomic transaction with a missing member is not a successful
            // idempotent delete. For the explicit success-if-missing policy use individual
            // conditional deletes; their progress still belongs to the entire logical write.
            if (values.Count == 1 || errorSuppressed?.Contains(HttpStatusCode.NotFound) == true)
            {
                foreach (TEntity entity in values)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    state.Submitted = true;
                    try
                    {
                        Response response = await singleOperation(entity, cancellationToken);
                        if (response.IsError)
                            throw new RequestFailedException(response);
                        state.PreviousWriteConfirmed = true;
                        state.Submitted = false;
                        if (response.Headers.ETag.HasValue)
                            entity.ETag = response.Headers.ETag.Value;
                    }
                    catch (RequestFailedException error) when (state.SingleAttemptProven
                        && errorSuppressed?.Contains(HttpStatusCode.NotFound) == true
                        && error.Status == 404 && error.ErrorCode is "ResourceNotFound" or "EntityNotFound")
                    {
                        state.Submitted = false;
                    }
                }
                return values;
            }

            foreach (List<TableTransactionAction> group in BuildBatchGroups(values, batchOperation))
            {
                cancellationToken.ThrowIfCancellationRequested();
                state.Submitted = true;
                Response<IReadOnlyList<Response>> response = await table.SubmitTransactionAsync(group, cancellationToken: cancellationToken);
                // A malformed or partial result never establishes definitive rejection; the
                // outer transaction may have committed. Mark it before interpreting receipts.
                if (response.GetRawResponse().IsError)
                    throw new RequestFailedException(response.GetRawResponse());
                state.PreviousWriteConfirmed = true;
                state.Submitted = false;
                if (response.Value.Count != group.Count)
                    throw new InvalidOperationException("Repository transaction receipt count did not match submission.");
                List<ITableEntity> batchedEntities = [.. group.Select(action => action.Entity)];
                for (int i = 0; i < response.Value.Count; i++)
                {
                    if (response.Value[i].IsError)
                        throw new RequestFailedException(response.Value[i]);
                    SetEtagByResponse(response.Value[i], i, batchedEntities);
                }
            }
            return values;
        }

        protected virtual async Task<IEnumerable<TEntity>> ExecuteBatchWithRetryAsync<TEntity>(
            DatabasePermissions permission,
            IEnumerable<TEntity> entities,
            Func<TEntity, CancellationToken, Task<Response>> singleOperation,
            Func<TEntity, TableTransactionAction> batchOperation,
            IEnumerable<HttpStatusCode>? errorSuppressed = null,
            CancellationToken cancellationToken = default)
            where TEntity : ITableEntity
        {
            _ = entities ?? throw new ArgumentNullException(nameof(entities));
            int count = entities.Count();

            List<Response> responses;

            if (count == 1)
            {
                TEntity entity = entities.Single();
                Response response = await singleOperation(entity, cancellationToken);

                if (response.Headers.ETag.HasValue)
                {
                    entity.ETag = response.Headers.ETag.Value;
                }
                responses = [response];
            }
            else
            {
                responses = count > 1
                    ? await ExecuteBatchAsync(permission, entities, batchOperation, cancellationToken: cancellationToken)
                    : throw new ArgumentNullException(nameof(entities));
            }

            List<HttpRequestException>? exceptions = null;
            foreach (Response response in responses)
            {
                if (response.IsError)
                {
                    HttpStatusCode errorCode = (HttpStatusCode)response.Status;
                    if (errorSuppressed == null || !errorSuppressed.Contains(errorCode))
                    {
                        string errorMessage = $"An Error occurred with status code {response.Status} while making changes to storage: {response.Content}";
                        logger?.LogError(errorMessage);
                        exceptions ??= [];
                        exceptions.Add(new HttpRequestException(errorMessage, inner: null, statusCode: errorCode));
                    }
                }
            }

            if (exceptions != null)
            {
                if (exceptions.Count == 1)
                {
                    throw exceptions.Single();
                }
                else if (exceptions.Count > 1)
                {
                    throw new AggregateException($"Error(s) occurred while executing transaction(s) on table: {typeof(T).Name}.", exceptions);
                }
            }

            return entities;
        }

        protected virtual async Task<List<Response>> ExecuteBatchAsync<TEntity>(
            DatabasePermissions permission,
            IEnumerable<TEntity> entities,
            Func<TEntity, TableTransactionAction> createOperation,
            CancellationToken cancellationToken = default)
            where TEntity : ITableEntity
        {
            List<List<TableTransactionAction>> batchOperationGroups = BuildBatchGroups(entities, createOperation);

            TableClient table = await GetTableAsync(permission, cancellationToken: cancellationToken);
            List<Response> result = [];
            foreach (List<TableTransactionAction> batchOperations in batchOperationGroups)
            {
                if (batchOperations.Count > 0)
                {
                    Response<IReadOnlyList<Response>> response = await table.SubmitTransactionAsync(batchOperations, cancellationToken: cancellationToken);

                    List<ITableEntity> batchedEntities = [.. batchOperations.Select(o => o.Entity)];
                    for (int i = 0; i < response.Value.Count; i++)
                    {
                        SetEtagByResponse(response.Value[i], i, batchedEntities);
                    }

                    result.AddRange(response.Value);
                }
            }

            return result;
        }

        private static List<List<TableTransactionAction>> BuildBatchGroups<TEntity>(IEnumerable<TEntity> entities,
            Func<TEntity, TableTransactionAction> createOperation) where TEntity : ITableEntity
        {
            List<List<TableTransactionAction>> batchOperationGroups = [];
            IEnumerable<IGrouping<string, TEntity>> groups = entities.GroupBy(r => r.PartitionKey);
            foreach (IGrouping<string, TEntity> group in groups)
            {
                List<TableTransactionAction> batchOperations = [];

                foreach (TEntity entity in group)
                {
                    TableTransactionAction batchOperation = createOperation(entity);
                    batchOperations.Add(batchOperation);

                    if (batchOperations.Count >= 100)
                    {
                        batchOperationGroups.Add(batchOperations);
                        batchOperations = [];
                    }
                }

                if (batchOperations.Count != 0)
                {
                    batchOperationGroups.Add(batchOperations);
                }
            }

            return batchOperationGroups;
        }

        protected virtual int? FigureMaxQueryPageSize(int limitRequested)
        {
            return limitRequested <= 0 ? 1000 : limitRequested;
        }

        protected virtual async Task<TableClient> GetTableAsync(DatabasePermissions permission, string? partition = null, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(TableName))
            {
                TableName = typeof(T).Name;
            }

            TableServiceClient serviceClient = await clientFactory.CreateClientAsync([permission], TableName, partition: partition, cancellationToken: cancellationToken);
            TableClient table = serviceClient.GetTableClient(TableName);
            if (clientFactory.ReportSemanticFailures && clientFactory.GuaranteesSingleAttemptWrites && permission != DatabasePermissions.Query)
                singleAttemptClients.GetValue(table, static _ => new SingleAttemptClient());
            return table;
        }

        private static List<EntityDictionary> ToTableEntities(IEnumerable<T> entities, bool preconditionCheck)
        {
            List<EntityDictionary> tableEntities = [];
            foreach (T entity in entities)
            {
                EntityDictionary tableEntity = DBEntityHelper.ToTableEntity(entity);
                if (!preconditionCheck)
                {
                    tableEntity.ETag = ETag.All;
                }

                tableEntities.Add(tableEntity);
            }

            return tableEntities;
        }

        private static void SetEtagByResponse(Response response, int responseIndex, List<ITableEntity> entities)
        {
            if (!response.IsError && response.Headers.ETag.HasValue)
            {
                ITableEntity target = response.Headers.TryGetValue("Location", out string? location) && TryParseKeys(location, out string? pk, out string? rk)
                    ? entities.Single(e => e.PartitionKey == pk && e.RowKey == rk)
                    : entities[responseIndex];
                target.ETag = response.Headers.ETag.Value;
            }
        }

        private static bool TryParseKeys(string location, [NotNullWhen(true)] out string? partitionKey, [NotNullWhen(true)] out string? rowKey)
        {
            Match match = KeysRegex().Match(location);
            if (match.Success && match.Groups.Count == 4)
            {
                partitionKey = match.Groups[2].Value;
                rowKey = match.Groups[3].Value;
                return true;
            }

            partitionKey = null;
            rowKey = null;
            return false;
        }

        private static string? ParsePartitionKey(string? input)
        {
            if (!string.IsNullOrWhiteSpace(input))
            {
                Match match = PartitionKeyRegex().Match(input);
                if (match.Success && match.Groups.Count == 2)
                {
                    return match.Groups[1].Value;
                }
            }

            return null;
        }

        [GeneratedRegex("(http|https)\\:\\/\\/.*\\(PartitionKey='([^']+)',RowKey='([^']+)'\\)")]
        private static partial Regex KeysRegex();

        [GeneratedRegex("PartitionKey\\s+eq\\s+'(.*)'")]
        private static partial Regex PartitionKeyRegex();
    }
}
