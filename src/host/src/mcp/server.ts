import {
  McpServer, fromJsonSchema, type JsonSchemaType, type jsonSchemaValidator, type CallToolResult,
} from '@modelcontextprotocol/server';
import type { CapabilityDescription } from '@skylineslink/contracts';
import { productCapabilities, type Capability } from '../catalog/catalog.ts';
import { productVersion as defaultProductVersion } from '../shared/identity.ts';
import { measureJson } from '../shared/json-budget.ts';
import { TransportBudgetError, type TransportLimits } from '../shared/limits.ts';
import { createToolHandlers, type HostOptions } from '../tool-handlers.ts';
import { toolAnnotations, toolPage } from './tool-pages.ts';

function schemaAdapter(schema: Capability['inputSchema'], validate: Capability['validateInput']) {
  const validator: jsonSchemaValidator = {
    getValidator<T>() {
      return (data: unknown) => {
        const checked = validate(data);
        return checked.valid
          ? { valid: true as const, data: data as T, errorMessage: undefined }
          : { valid: false as const, data: undefined, errorMessage: checked.issues.map((i) => `${i.path}: ${i.code}`).join('; ') };
      };
    },
  };
  return fromJsonSchema<Record<string, unknown>>(schema as JsonSchemaType, validator);
}

function presentMcpResult(structuredContent: Record<string, unknown>, isError: boolean, capability: Capability, limits: TransportLimits): CallToolResult {
  if (isError) {
    return { isError: true, structuredContent, content: [{ type: 'text', text: JSON.stringify(structuredContent) }] };
  }
  const text = { type: 'text' as const, text: '' };
  const response: CallToolResult = { structuredContent, content: [text] };
  const fixedBytes = measureJson(response, limits);
  if (capability.id === 'capabilities.describe' && capability.schemaRevision === '1') {
    const { capabilityId, schemaRevision, inputSchema, outputSchema } = structuredContent as unknown as CapabilityDescription;
    text.text = JSON.stringify({ capabilityId, schemaRevision, inputSchemaId: inputSchema.$id, outputSchemaId: outputSchema.$id });
  } else {
    text.text = JSON.stringify(structuredContent);
  }
  // The measured envelope has already budgeted the two quotes of the empty string.
  if (Buffer.byteLength(JSON.stringify(text.text), 'utf8') - 2 > limits.messageBytes - fixedBytes)
    throw new TransportBudgetError('输出超过字节上限。');
  return response;
}

// Bind the catalogue once per transport. Each SDK exchange still gets a new
// server. Request IDs, arguments and replies stay inside the call handler.
export function createMcpServerFactory(options: HostOptions): () => McpServer {
  const catalog = options.capabilities ?? productCapabilities;
  const handlers = createToolHandlers(options, presentMcpResult);
  const names = new Set<string>();
  const tools = catalog.map(capability => {
    if (names.has(capability.toolName)) throw new Error('能力目录中存在重复工具名。');
    names.add(capability.toolName);
    const config = {
      description: capability.description,
      inputSchema: schemaAdapter(capability.inputSchema, capability.validateInput),
      outputSchema: schemaAdapter(capability.outputSchema, capability.validateOutput),
      annotations: toolAnnotations(capability.effect),
    };
    return { name: capability.toolName, config, invoke: handlers(capability) };
  });
  return () => {
    const server = new McpServer({ name: 'SkylinesLink', version: options.productVersion ?? defaultProductVersion });
    for (const { name, config, invoke } of tools) server.registerTool(name, config, invoke);
    if (tools.length) server.server.setRequestHandler('tools/list', request => toolPage(catalog, request.params?.cursor));
    return server;
  };
}

export function createMcpServer(options: HostOptions): McpServer {
  return createMcpServerFactory(options)();
}
