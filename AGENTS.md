# Code generation instructions

- When generating or changing code, put every opening brace (`{`) on its own new line.
- Always use braces (`{` and `}`) for code blocks, including blocks with only one statement. Do not use single-line control-flow bodies.
- Do not use more than one ternary (`? :`) expression on a single line. Avoid nested ternary expressions; use `if` statements or split the expression across lines instead.

For example, write:

```csharp
for (int index = 0; index < tabs.Length; index++)
{
    MarkSelected(tabs[index], index == (int)view);
}
```

Instead of:

```csharp
for (int index = 0; index < tabs.Length; index++)
    MarkSelected(tabs[index], index == (int)view);
```

For ternary expressions, write:

```csharp
if (comparison == 0)
{
    return left.CompareTo(right);
}
return ascending ? comparison : -comparison;
```

Instead of:

```csharp
return comparison == 0 ? left.CompareTo(right) : ascending ? comparison : -comparison;
```
