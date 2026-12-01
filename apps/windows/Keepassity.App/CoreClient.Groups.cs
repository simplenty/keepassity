// SPDX-License-Identifier: GPL-3.0-or-later
// Thin P/Invoke wrapper around the keepassity FFI v1 contract.
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Keepassity.App;

public sealed partial class CoreClient : ICoreClient
{

    public async Task<List<GroupDto>> ListGroupsAsync()
        => await CallAsync<List<GroupDto>>("{\"command\":\"list_groups\"}")
            .ConfigureAwait(false);

    public async Task<string> CreateGroupAsync(string parentUuid, string name)
    {
        string command = JsonSerializer.Serialize(new
        {
            command = "create_group",
            parent_uuid = parentUuid,
            name,
        });
        CreateGroupResponse response = await CallAsync<CreateGroupResponse>(command)
            .ConfigureAwait(false);
        return response.Uuid;
    }

    public async Task RenameGroupAsync(string uuid, string name)
        => _ = await CallAsync<JsonElement>(JsonSerializer.Serialize(new
        {
            command = "rename_group",
            uuid,
            name,
        })).ConfigureAwait(false);

    public async Task<bool> DeleteGroupAsync(string uuid)
    {
        JsonElement result = await CallAsync<JsonElement>(JsonSerializer.Serialize(new
        {
            command = "delete_group",
            uuid,
        })).ConfigureAwait(false);
        return result.TryGetProperty("recycled", out JsonElement recycled) &&
               recycled.ValueKind == JsonValueKind.True;
    }

    public async Task<List<EntrySummaryDto>> ListEntriesAsync(string? groupUuid = null)
    {
        string command = groupUuid is null
            ? "{\"command\":\"list_entries\",\"include_subgroups\":true}"
            : JsonSerializer.Serialize(new
            {
                command = "list_entries",
                group_uuid = groupUuid,
                include_subgroups = true,
            });
        return await CallAsync<List<EntrySummaryDto>>(command).ConfigureAwait(false);
    }

    public async Task<EntryFullDto> GetEntryAsync(string uuid)
        => await CallAsync<EntryFullDto>(JsonSerializer.Serialize(new
        {
            command = "get_entry",
            uuid,
        })).ConfigureAwait(false);

    public async Task<List<SearchMatchDto>> SearchAsync(string query)
    {
        string command = JsonSerializer.Serialize(new
        {
            command = "search",
            query,
            limit = 200,
        });
        SearchResponseDto response = await CallAsync<SearchResponseDto>(command).ConfigureAwait(false);
        return response.Matches;
    }

    public async Task<string> CreateEntryAsync(string groupUuid, string title, string username,
        string password, string url, string notes)
    {
        string command = JsonSerializer.Serialize(new
        {
            command = "create_entry",
            group_uuid = groupUuid,
            fields = new Dictionary<string, string>
            {
                ["Title"] = title,
                ["UserName"] = username,
                ["Password"] = password,
                ["URL"] = url,
                ["Notes"] = notes,
            },
        });
        CreateEntryResponse response = await CallAsync<CreateEntryResponse>(command)
            .ConfigureAwait(false);
        return response.Uuid;
    }

    public async Task UpdateEntryAsync(string uuid, string title, string username,
        string password, string url, string notes, IReadOnlyList<string> tags)
    {
        string command = JsonSerializer.Serialize(new
        {
            command = "update_entry",
            uuid,
            patch = new Dictionary<string, object>
            {
                ["Title"] = title,
                ["UserName"] = username,
                ["Password"] = password,
                ["URL"] = url,
                ["Notes"] = notes,
                ["tags"] = tags,
            },
        });
        _ = await CallAsync<JsonElement>(command).ConfigureAwait(false);
    }

    public async Task DeleteEntryAsync(string uuid)
        => _ = await CallAsync<JsonElement>(JsonSerializer.Serialize(new
        {
            command = "delete_entry",
            uuid,
            permanent = false,
        })).ConfigureAwait(false);

    public async Task MoveEntryAsync(string uuid, string groupUuid)
        => _ = await CallAsync<JsonElement>(JsonSerializer.Serialize(new
        {
            command = "move_entry",
            uuid,
            group_uuid = groupUuid,
        })).ConfigureAwait(false);
}
