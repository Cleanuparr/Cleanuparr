const CONFIG_SECTION_ATTRIBUTES = new Set(['id', 'title', 'description', 'badge', 'className']);
const SECTION_TITLE_ATTRIBUTES = new Set(['id']);
const PREFIXED_SECTION_ATTRIBUTES = new Set(['prefix']);

function generateIdFromTitle(title, prefix) {
  const baseId = title
    .toLowerCase()
    .replace(/[^a-z0-9\s-]/g, '')
    .replace(/\s+/g, '-')
    .replace(/-+/g, '-')
    .trim();

  return prefix ? `${prefix}-${baseId}` : baseId;
}

function getAttribute(node, name) {
  return node.attributes?.find(
    (attribute) => attribute.type === 'mdxJsxAttribute' && attribute.name === name,
  )?.value;
}

function readStringAttribute(node, name, file) {
  const value = getAttribute(node, name);
  if (value === undefined) {
    return undefined;
  }
  if (typeof value !== 'string') {
    throw new TypeError(`${file}: <${node.name}> attribute "${name}" must be a string literal`);
  }
  return value;
}

function assertKnownAttributes(node, known, file) {
  for (const attribute of node.attributes ?? []) {
    if (attribute.type !== 'mdxJsxAttribute') {
      throw new Error(`${file}: <${node.name}> has an unknown attribute`);
    }
    if (!known.has(attribute.name)) {
      throw new Error(`${file}: <${node.name}> has an unknown attribute "${attribute.name}"`);
    }
  }
}

function collectText(node) {
  if (node.type === 'text' || node.type === 'inlineCode') {
    return node.value;
  }
  if (node.type === 'break') {
    return '';
  }
  return (node.children ?? []).map(collectText).join('');
}

function createHeading(depth, value, id, badge) {
  const hProperties = { id };
  if (badge) {
    hProperties['data-badge'] = badge;
  }
  return {
    type: 'heading',
    depth,
    data: { hProperties, sectionId: id },
    children: [{ type: 'text', value }],
  };
}

// Search results show a heading without its section, so headings that share a name need the section name
function labelRepeatedHeadings(fields) {
  for (const { heading, title, section } of fields) {
    const isRepeated = fields.filter((field) => field.title === title).length > 1;
    if (isRepeated && section) {
      heading.data.searchLabel = ` (${section})`;
    }
  }
}

export default function remarkSectionHeadings() {
  return (tree, file) => {
    const fileName = file?.path ?? 'unknown file';
    const fields = [];
    let currentSection;

    const walkChildren = (node, prefix) => {
      if (!node.children) {
        return;
      }
      node.children = node.children.flatMap((child) => walkNode(child, prefix));
    };

    const walkNode = (node, prefix) => {
      if (node.type === 'heading' && node.depth === 2) {
        currentSection = collectText(node).trim();
      }

      if (node.type !== 'mdxJsxFlowElement' && node.type !== 'mdxJsxTextElement') {
        walkChildren(node, prefix);
        return [node];
      }

      if (node.name === 'PrefixedSection') {
        assertKnownAttributes(node, PREFIXED_SECTION_ATTRIBUTES, fileName);
        const sectionPrefix = readStringAttribute(node, 'prefix', fileName);
        const holder = { children: node.children ?? [] };
        walkChildren(holder, sectionPrefix ?? prefix);
        return holder.children;
      }

      if (node.name === 'SectionTitle') {
        assertKnownAttributes(node, SECTION_TITLE_ATTRIBUTES, fileName);
        const title = (node.children ?? []).map(collectText).join('').trim();
        if (!title) {
          throw new Error(`${fileName}: <SectionTitle> needs text`);
        }
        const id = readStringAttribute(node, 'id', fileName) || generateIdFromTitle(title);
        currentSection = title;
        return [createHeading(2, title, id)];
      }

      if (node.name === 'ConfigSection') {
        assertKnownAttributes(node, CONFIG_SECTION_ATTRIBUTES, fileName);
        const title = readStringAttribute(node, 'title', fileName);
        if (typeof title !== 'string' || !title.trim()) {
          throw new Error(`${fileName}: <ConfigSection> needs a string title`);
        }
        const id = readStringAttribute(node, 'id', fileName) || generateIdFromTitle(title, prefix);
        const description = readStringAttribute(node, 'description', fileName);
        const badge = readStringAttribute(node, 'badge', fileName);

        node.attributes = (node.attributes ?? []).filter(
          (attribute) => attribute.type === 'mdxJsxAttribute' && attribute.name === 'className',
        );

        const heading = createHeading(3, title, id, badge);
        fields.push({ heading, title, section: currentSection });

        const holder = { children: node.children ?? [] };
        walkChildren(holder, prefix);

        const children = [heading];
        if (description) {
          children.push({
            type: 'paragraph',
            children: [{ type: 'text', value: description }],
          });
        }
        children.push(...holder.children);
        node.children = children;
        return [node];
      }

      walkChildren(node, prefix);
      return [node];
    };

    walkChildren(tree, undefined);
    labelRepeatedHeadings(fields);
  };
}

function walkEstree(node, visit) {
  if (!node || typeof node !== 'object') {
    return;
  }
  if (Array.isArray(node)) {
    node.forEach((child) => walkEstree(child, visit));
    return;
  }
  visit(node);
  for (const value of Object.values(node)) {
    if (value && typeof value === 'object') {
      walkEstree(value, visit);
    }
  }
}

export function remarkRestoreSectionIds() {
  return (tree) => {
    const idMap = new Map();

    const walkHeadings = (node) => {
      if (!node || typeof node !== 'object') {
        return;
      }
      if (node.type === 'heading' && node.data?.sectionId) {
        const currentId = node.data.hProperties?.id;
        if (currentId) {
          idMap.set(currentId, node.data.sectionId);
        }
        node.data.id = node.data.sectionId;
        node.data.hProperties.id = node.data.sectionId;
        if (node.data.searchLabel) {
          node.children.push({
            type: 'mdxJsxTextElement',
            name: 'span',
            attributes: [{ type: 'mdxJsxAttribute', name: 'hidden', value: null }],
            children: [{ type: 'text', value: node.data.searchLabel }],
          });
        }
        return;
      }
      (node.children ?? []).forEach(walkHeadings);
    };

    walkHeadings(tree);
    if (idMap.size === 0) {
      return;
    }

    const walkToc = (node) => {
      walkEstree(node, (value) => {
        if (
          value.type === 'Property' &&
          (value.key?.name === 'id' || value.key?.value === 'id') &&
          value.value?.type === 'Literal' &&
          typeof value.value.value === 'string' &&
          idMap.has(value.value.value)
        ) {
          value.value.value = idMap.get(value.value.value);
        }
      });
    };

    for (const child of tree.children ?? []) {
      if (child.type === 'mdxjsEsm') {
        walkToc(child);
      }
    }
  };
}
