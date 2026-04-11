# Copilot Instructions

## 项目指南
- For this repo, when documenting classes, add comments for fields and methods, and make method comments as detailed as practical.
- 以后计划尽量写成中文。
- 该仓库当前偏好将 XML 文档注释尽量写成单行模式，例如 /// <summary> ... </summary>。
- 创建计划后必须直接开始执行，不要停下来等待其再次确认。
- 该仓库当前希望清理上层转发代码中的 ConfigureAwait(false)，仅在真正底层需要处保留。
- 该仓库测试优先使用 xUnit 3。
- 在细化设备接口测试时，确保每个接口使用不同参数进行覆盖测试，而不是整套流程复用同一组参数。
- 在该仓库中，尽量不要把方法或委托作为参数传递，优先使用实体类或显式。
- 在该仓库中，遇到多个条件判断时，优先使用逐段 if 的快速返回写法，不要用多段 && 串联返回，例如先判空、再判映射、再判 TryGetValue，最后 return true。