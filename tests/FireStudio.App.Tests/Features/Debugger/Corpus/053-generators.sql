-- run: select * from use_generators
create procedure use_generators returns (a bigint, b bigint, c bigint)
as
begin
  a = gen_id(seq_a, 1);
  b = next value for seq_b;
  c = gen_id(seq_a, 0);
  suspend;
end
